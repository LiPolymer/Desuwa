using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

/// <summary>
/// Creator-facing structural & dependency summary extracted directly from a scene JSON file
/// without instantiating plugin models.
/// </summary>
public sealed record SceneSummary(
    int ElementCount,
    int ModifierCount,
    int PrefabCount,
    int DriverSlotCount,
    int VariableCount,
    IReadOnlyList<string> Plugins,
    long FileSizeBytes,
    string FilePath) {
    public int SignalNodeCount { get; init; }
    public string StructureLine =>
        $"元素 {ElementCount} · 修饰器 {ModifierCount}" +
        (PrefabCount > 0 ? $" · 预置 {PrefabCount}" : "") +
        (DriverSlotCount > 0 ? $" · 驱动槽 {DriverSlotCount}" : "") +
        (VariableCount > 0 ? $" · 变量 {VariableCount}" : "") +
        (SignalNodeCount > 0 ? $" · 信号节点 {SignalNodeCount}" : "");

    public bool HasPrefabs => PrefabCount > 0;
    public bool HasDrivers => DriverSlotCount > 0;
    public bool HasVariables => VariableCount > 0;
    public string PluginsLine => Plugins.Count == 0 ? "仅基础容器" : string.Join("、", Plugins);
    public string FileSizeLine => WallpaperPackage.FormatBytes(FileSizeBytes);

    internal static Task<SceneSummary?> TryReadFileAsync(string path, CancellationToken token) =>
        Task.Run(async () => {
            try {
                var bytes = await File.ReadAllBytesAsync(path, token);
                token.ThrowIfCancellationRequested();
                return Read(bytes, path, token);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
                // A valid JSON document can still have malformed scene records.
                return null;
            }
        }, token);

    static SceneSummary Read(byte[] bytes, string path, CancellationToken token) {
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 256, AllowDuplicateProperties = false });
        var data = json.RootElement;
        int elements = 0;
        int modifiers = 0;
        int prefabs = 0;
        int driverSlots = 0;
        int variables = 0;
        var plugins = new HashSet<string>(StringComparer.Ordinal);

        if (data.TryGetProperty("root", out var root) && root.ValueKind == JsonValueKind.Object)
            VisitElement(root);

        if (data.TryGetProperty("variables", out var vars) && vars.ValueKind == JsonValueKind.Array) {
            foreach (var v in vars.EnumerateArray()) {
                variables++;
                CountDrivers(v);
            }
        }

        int signalNodes = 0;
        if (data.TryGetProperty("blockBoard", out var board)) {
            if (board.TryGetProperty("detached", out var blocks)) {
                foreach (var block in blocks.EnumerateArray()) {
                    if (block.TryGetProperty("element", out var element)) VisitElement(element);
                    if (block.TryGetProperty("modifier", out var modifier)) VisitModifier(modifier);
                    if (!block.TryGetProperty("placements", out var saved)) continue;
                    foreach (var entry in saved.EnumerateArray()) {
                        if (entry.TryGetProperty("type", out var type) && type.GetString() is { } id) RecordPlugin(id);
                        if (entry.TryGetProperty("placement", out var placement)) CountDrivers(placement);
                    }
                }
            }
            if (board.TryGetProperty("nodes", out var nodes)) {
                foreach (var node in nodes.EnumerateArray()) {
                    signalNodes++;
                    if (node.TryGetProperty("variables", out var outputs))
                        foreach (var output in outputs.EnumerateArray()) CountDrivers(output);
                }
            }
        }

        return new SceneSummary(
            elements,
            modifiers,
            prefabs,
            driverSlots,
            variables,
            plugins.OrderBy(static p => p, StringComparer.Ordinal).ToArray(),
            bytes.LongLength,
            path) { SignalNodeCount = signalNodes };

        void VisitModifier(JsonElement mod) {
            modifiers++;
            if (mod.TryGetProperty("type", out var modType) && modType.GetString() is { } modTypeId) {
                RecordPlugin(modTypeId);
                if (modTypeId == DesuwaFrameworkPlugin.PrefabModifierTypeId)
                    prefabs++;
            }
            CountDrivers(mod);
        }

        void VisitElement(JsonElement el) {
            elements++;
            if (el.TryGetProperty("type", out var typeProp) && typeProp.GetString() is { } typeId) {
                RecordPlugin(typeId);
                if (typeId == DesuwaFrameworkPlugin.PrefabElementTypeId)
                    prefabs++;
            }
            CountDrivers(el);

            if (el.TryGetProperty("modifiers", out var mods) && mods.ValueKind == JsonValueKind.Array) {
                foreach (var mod in mods.EnumerateArray()) VisitModifier(mod);
            }

            if (el.TryGetProperty("arrangement", out var arr) && arr.ValueKind == JsonValueKind.Object)
                VisitArrangement(arr);

            if (el.TryGetProperty("inactiveArrangements", out var inactive) && inactive.ValueKind == JsonValueKind.Array) {
                foreach (var arrItem in inactive.EnumerateArray())
                    VisitArrangement(arrItem);
            }

            if (el.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array) {
                foreach (var child in children.EnumerateArray())
                    VisitElement(child);
            }
        }

        void VisitArrangement(JsonElement arr) {
            if (arr.TryGetProperty("type", out var arrType) && arrType.GetString() is { } arrTypeId)
                RecordPlugin(arrTypeId);
            CountDrivers(arr);
            if (arr.TryGetProperty("placements", out var placements) && placements.ValueKind == JsonValueKind.Array) {
                foreach (var placement in placements.EnumerateArray())
                    CountDrivers(placement);
            }
        }

        void CountDrivers(JsonElement obj) {
            token.ThrowIfCancellationRequested();
            if (obj.ValueKind != JsonValueKind.Object ||
                !obj.TryGetProperty("drivers", out var drv) ||
                drv.ValueKind != JsonValueKind.Object)
                return;

            foreach (var slotProp in drv.EnumerateObject()) {
                if (slotProp.Value.ValueKind == JsonValueKind.Array && slotProp.Value.GetArrayLength() > 0) {
                    driverSlots++;
                    VisitDriverArray(slotProp.Value);
                }
            }
        }

        void VisitDriverArray(JsonElement arr) {
            foreach (var op in arr.EnumerateArray()) {
                if (op.ValueKind != JsonValueKind.Object)
                    continue;
                if (op.TryGetProperty("operation", out var src) && src.GetString() is { } srcId)
                    RecordPlugin(srcId);
                CountDrivers(op);
                if (op.TryGetProperty("stacks", out var stacks) && stacks.ValueKind == JsonValueKind.Object) {
                    foreach (var stack in stacks.EnumerateObject()) {
                        if (stack.Value.ValueKind == JsonValueKind.Array)
                            VisitDriverArray(stack.Value);
                    }
                }
            }
        }

        void RecordPlugin(string typeId) {
            int colon = typeId.IndexOf(':');
            if (colon > 0)
                plugins.Add(typeId[..colon]);
        }
    }
}
