using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal readonly record struct FileStamp(long Size, long Written) {
    internal static FileStamp Read(string path) {
        var file = new FileInfo(path);
        return file.Exists ? new(file.Length, file.LastWriteTimeUtc.Ticks) : new(-1, 0);
    }
}

// One entry per occurrence, never a live FileSlot or an Element. The gallery's
// distinct file list and the asset manager's use counts have different semantics.
internal sealed class SceneDependencies {
    internal readonly record struct Site(Guid ElementId, string Name, string Slot);
    internal readonly List<(AssetId Id, Site Site)> Managed = [];
    internal readonly List<(FileSlotType Type, string Path, Site Site)> External = [];
    internal bool Incomplete { get; private set; }

    internal static SceneDependencies Live(PluginRegistry registry, SceneDocument document) {
        // Unavailable models have no getters. Their retained state is still part of this document.
        if (document.MissingTypes.Count != 0 || document.Variables.HasUnknownReferences())
            return Read(registry, new SceneSerializer(registry).Serialize(document), document);
        var result = new SceneDependencies();
        result.ReadSlots(registry, document, includeManaged: true);
        return result;
    }

    static string Label(ModelRegistration? entry, string fallback) => entry switch {
        ElementRegistration element => element.Catalog?.Name ?? fallback,
        ModifierRegistration modifier => modifier.Catalog?.Name ?? fallback,
        ArrangementRegistration layout => layout.ArrangementName ?? fallback,
        PlacementRegistration placement => placement.Owner.ArrangementName ?? fallback,
        _ => fallback
    };

    void ReadSlots(PluginRegistry registry, SceneDocument document, bool includeManaged) {
        ContentGraph.VisitReferences(document, registry, hit => {
            var site = new Site(
                hit.OwningElement?.Id ?? document.Root.Id,
                hit.OwningElement?.Name ?? document.Root.Name,
                Label(hit.Registration, hit.SlotName));
            if (hit.Reference.Kind == ReferenceKind.File && hit.Reference.FileSlotType is { } slotType) {
                switch (hit.Reference.File) {
                    case FileReference.Managed asset when includeManaged:
                        Managed.Add((asset.AssetId, site));
                        break;
                    case FileReference.External file:
                        External.Add((slotType, file.Path, site));
                        break;
                }
            } else if (includeManaged && hit.Reference.AssetId is { } assetId) {
                Managed.Add((assetId, site));
            } else if (hit.Reference.File is FileReference.External) {
                Incomplete = true;
            }
        });
    }

    // Tagged references remain discoverable without constructing plugin models.
    // Resolve real slots only for editable external references.
    internal static SceneDependencies Read(PluginRegistry registry, byte[] bytes, SceneDocument? live = null) {
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 256, AllowDuplicateProperties = false });
        var data = json.RootElement;
        int version = data.GetProperty("schemaVersion").GetInt32();
        if (version is < SceneSerializer.MinimumVersion or > SceneSerializer.CurrentVersion || data.GetProperty("id").GetGuid() == Guid.Empty)
            throw new JsonException("无法识别场景版本或标识。");
        var root = data.GetProperty("root");
        if (root.GetProperty("children").ValueKind != JsonValueKind.Array)
            throw new JsonException("场景根节点不是容器。");
        var result = new SceneDependencies();
        int externalCount = 0;
        ReadElement(root);
        var rootId = root.GetProperty("id").GetGuid();
        var rootName = root.GetProperty("name").GetString() ?? "";
        if (data.TryGetProperty("variables", out var variables))
            Scan(variables, new Site(rootId, rootName, "变量"));
        if (data.TryGetProperty("blockBoard", out var board)) {
            foreach (var block in board.GetProperty("detached").EnumerateArray()) {
                var id = rootId;
                var name = rootName;
                if (block.TryGetProperty("element", out var element)) {
                    ReadElement(element);
                    id = element.GetProperty("id").GetGuid();
                    name = element.GetProperty("name").GetString() ?? "";
                } else ReadRecord(block.GetProperty("modifier"), id, name);
                foreach (var saved in block.GetProperty("placements").EnumerateArray()) {
                    var type = saved.GetProperty("type").GetString() ?? throw new JsonException();
                    ScanRecord(saved.GetProperty("placement"), new Site(id, name, Label(registry.Find(type), type)));
                }
            }
            foreach (var node in board.GetProperty("nodes").EnumerateArray())
                Scan(node.GetProperty("variables"), new Site(rootId, rootName, node.GetProperty("name").GetString() ?? "输出"));
        }
        if (externalCount != 0) {
            result.ReadSlots(registry, live ?? new SceneSerializer(registry).Deserialize(bytes), includeManaged: false);
            if (result.External.Count != externalCount)
                result.Incomplete = true;
        }
        return result;

        void ReadElement(JsonElement element) {
            var id = element.GetProperty("id").GetGuid();
            var name = element.GetProperty("name").GetString() ?? "";
            ReadRecord(element, id, name);
            foreach (var modifier in element.GetProperty("modifiers").EnumerateArray())
                ReadRecord(modifier, id, name);
            if (!element.TryGetProperty("children", out var children))
                return;
            foreach (var child in children.EnumerateArray())
                ReadElement(child);
            ReadLayout(element.GetProperty("arrangement"));
            if (element.TryGetProperty("inactiveArrangements", out var inactive))
                foreach (var layout in inactive.EnumerateArray())
                    ReadLayout(layout);

            void ReadLayout(JsonElement layout) {
                var site = ReadRecord(layout, id, name);
                foreach (var placement in layout.GetProperty("placements").EnumerateArray()) {
                    ScanRecord(placement, site with { ElementId = placement.GetProperty("childId").GetGuid() });
                }
            }
        }

        Site ReadRecord(JsonElement record, Guid id, string name) {
            var type = record.GetProperty("type").GetString() ?? throw new JsonException();
            var site = new Site(id, name, Label(registry.Find(type), type));
            ScanRecord(record, site);
            return site;
        }

        void ScanRecord(JsonElement record, Site site) {
            if (record.TryGetProperty("state", out var state)) Scan(state, site);
            if (record.TryGetProperty("drivers", out var drivers)) Scan(drivers, site);
        }

        void Scan(JsonElement node, Site site) {
            if (node.ValueKind == JsonValueKind.Array) {
                foreach (var item in node.EnumerateArray())
                    Scan(item, site);
                return;
            }
            if (node.ValueKind != JsonValueKind.Object)
                return;
            foreach (var property in node.EnumerateObject()) {
                if (property.NameEquals("$asset"u8)) {
                    var value = property.Value.GetGuid();
                    if (value == Guid.Empty)
                        throw new JsonException("无效素材标识。");
                    result.Managed.Add((new AssetId(value), site));
                } else if (property.NameEquals("$file"u8) || property.NameEquals("folder"u8) && node.TryGetProperty("$collection", out _)) {
                    externalCount++;
                } else if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) {
                    Scan(property.Value, site);
                }
            }
        }
    }
}
