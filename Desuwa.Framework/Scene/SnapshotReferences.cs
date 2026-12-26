using System.Text.Json.Nodes;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Scene;

// The template may be unavailable. Use the same reserved tags as the on-disk asset index,
// never arbitrary GUIDs in plugin JSON. A snapshot can contain multiple nested file slots.
internal static class SnapshotReferences {
    internal static void VisitResource(DriverValue value, PluginRegistry registry, Action<ContentReference> visit) {
        if (value.ResourceType is not { } type || value.AsResource() is not FileReference file) return;
        var slot = registry.ResourceSlot(type);
        visit(new(ReferenceKind.File, File: file, FileSlotType: slot, SlotName: slot?.Name ?? type.Id,
            AssetId: file is FileReference.Managed managed ? managed.AssetId : null));
    }

    internal static DriverValue RemapResource(DriverValue value, Func<Guid, Guid?> resolve,
        Func<FileReference?, FileReference?>? remapFile) {
        if (value.ResourceType is not { } type || value.AsResource() is not FileReference file) return value;
        if (file is FileReference.Managed asset && resolve(asset.AssetId.Value) is { } next && next != asset.AssetId.Value)
            file = asset with { AssetId = new AssetId(next) };
        return DriverValue.FromResource(type, remapFile == null ? file : remapFile(file));
    }

    internal static void Visit(IPrefabInstance prefab, PluginRegistry registry, Action<ContentReference> visit,
        Action<FileSlotType, Func<FileReference?>, Action<FileReference?>>? edit = null) {
        foreach (var (key, value) in prefab.Overrides) {
            if (value.TryGetSignal(out var signal)) {
                VisitResource(signal, registry, visit);
                if (edit != null && signal.ResourceType is { } resource && registry.ResourceSlot(resource) is { } slot) {
                    var current = signal.AsResource() as FileReference;
                    edit(slot, () => current, next => current = next);
                    if (current != signal.AsResource()) prefab.SetOverride(key, DriverValue.FromResource(resource, current));
                }
                continue;
            }
            var root = value.ReadJson();
            bool changed = false;
            foreach (var tag in Tags(root)) {
                if (!IsFile(tag)) {
                    var asset = AssetId.Read(tag)!.Value;
                    visit(new(ReferenceKind.Asset, TargetId: asset.Value, AssetId: asset));
                    continue;
                }
                var file = FileReference.Decode(tag)!;
                var type = SlotType(registry, tag, file);
                visit(new(ReferenceKind.File, File: file, FileSlotType: type, SlotName: type?.Name,
                    AssetId: file is FileReference.Managed managed ? managed.AssetId : null));
                if (edit == null || type == null) continue;
                FileReference? current = file;
                edit(type, () => current, next => current = next);
                if (current == file) continue;
                Replace(ref root, tag, current);
                changed = true;
            }
            if (changed) prefab.SetOverride(key, ParameterValue.FromJson(root));
        }
    }

    internal static ParameterValue Remap(ParameterValue value, Func<Guid, Guid?> resolve,
        Func<FileReference?, FileReference?>? remapFile) {
        if (value.TryGetSignal(out var signal)) return RemapResource(signal, resolve, remapFile);
        var root = value.ReadJson();
        bool changed = false;
        foreach (var tag in Tags(root)) {
            if (tag.ContainsKey("$asset")) {
                var id = AssetId.Read(tag)!.Value.Value;
                if (resolve(id) is { } next && next != id) {
                    tag["$asset"] = next.ToString("D");
                    changed = true;
                }
            }
            if (remapFile == null || !IsFile(tag)) continue;
            var file = FileReference.Decode(tag);
            var mapped = remapFile(file);
            if (mapped == file) continue;
            Replace(ref root, tag, mapped);
            changed = true;
        }
        return changed ? ParameterValue.FromJson(root) : value;
    }

    static bool IsFile(JsonObject tag) => tag.ContainsKey("$file") || tag.ContainsKey("extension");

    static FileSlotType? SlotType(PluginRegistry registry, JsonObject tag, FileReference file) {
        if (tag["$slot"] is JsonValue hint && hint.TryGetValue<string>(out var id))
            return registry.FileAssets.FirstOrDefault(kind => kind.Id == id)?.Type;
        var path = file is FileReference.External ext ? ext.Path : "asset" + file.FileExtension;
        return registry.FileAssets.FirstOrDefault(kind => kind.Type.Accepts(path))?.Type;
    }

    static void Replace(ref JsonNode? root, JsonObject tag, FileReference? file) {
        var next = FileReference.Encode(file);
        if (next != null && tag["$slot"] is { } slot) next["$slot"] = slot.DeepClone();
        if (tag.Parent == null) root = next;
        else tag.ReplaceWith(next);
    }

    static IEnumerable<JsonObject> Tags(JsonNode? node) {
        if (node is JsonObject obj) {
            if (obj.ContainsKey("$asset") || obj.ContainsKey("$file")) {
                yield return obj;
                yield break;
            }
            for (int i = 0; i < obj.Count; i++)
                foreach (var tag in Tags(obj.GetAt(i).Value)) yield return tag;
        } else if (node is JsonArray array) {
            for (int i = 0; i < array.Count; i++)
                foreach (var tag in Tags(array[i])) yield return tag;
        }
    }
}
