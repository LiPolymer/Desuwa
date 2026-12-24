using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;

namespace Desuwa.Services;

/// <summary>
/// Persists per-scene exposed variable overrides outside scene.json under
/// <c>scenes/overrides/&lt;sceneId&gt;.json</c>.
/// </summary>
internal sealed class VariableOverrideStore {
    const int CurrentSchemaVersion = 1;
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly string _directory;

    internal event Action<string>? Changed;

    internal VariableOverrideStore(string scenesDirectory) =>
        _directory = Path.Combine(Path.GetFullPath(scenesDirectory), "overrides");

    internal string GetPath(string sceneId) => Path.Combine(_directory, $"{sceneId}.json");

    internal byte[]? ReadRawBytes(string sceneId) {
        var path = GetPath(sceneId);
        try {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    internal Dictionary<Guid, DriverValue> Load(string sceneId) {
        var result = new Dictionary<Guid, DriverValue>();
        var bytes = ReadRawBytes(sceneId);
        if (bytes == null || bytes.Length == 0)
            return result;

        try {
            if (JsonNode.Parse(bytes) is not JsonObject root)
                return result;
            if (root["values"] is not JsonObject values)
                return result;

            foreach (var (key, node) in values) {
                if (!Guid.TryParse(key, out var id) || id == Guid.Empty)
                    continue;
                if (node is not JsonObject entry)
                    continue;
                if (entry["kind"] is not JsonValue kindVal || !kindVal.TryGetValue<string>(out var kindName))
                    continue;
                if (!entry.TryGetPropertyValue("value", out var valueNode))
                    continue;
                try {
                    var kind = DriverCodec.ParseValueKind(kindName);
                    result[id] = DriverCodec.DecodeValue(valueNode, kind);
                } catch (JsonException) {
                    // Ignore malformed or unknown entries rather than blocking scene load.
                }
            }
        } catch (JsonException) {
            // Corrupt override file falls back cleanly to defaults.
        }
        return result;
    }

    internal void Save(string sceneId, IReadOnlyDictionary<Guid, DriverValue> values) {
        var path = GetPath(sceneId);
        if (values.Count == 0) {
            if (TryDeleteFile(path))
                Changed?.Invoke(sceneId);
            return;
        }

        var map = new JsonObject();
        foreach (var (id, value) in values) {
            map[id.ToString("D")] = new JsonObject {
                ["kind"] = DriverCodec.GetKindName(value.Kind),
                ["value"] = DriverCodec.EncodeValue(value, value.Kind)
            };
        }

        var root = new JsonObject {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["values"] = map
        };

        Directory.CreateDirectory(_directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
        WriteAtomic(path, bytes);
        Changed?.Invoke(sceneId);
    }

    internal bool SetValue(string sceneId, Guid variableId, DriverValue value) {
        var values = Load(sceneId);
        if (values.TryGetValue(variableId, out var existing) && existing == value)
            return false;
        values[variableId] = value;
        Save(sceneId, values);
        return true;
    }

    internal bool RemoveValue(string sceneId, Guid variableId) {
        var values = Load(sceneId);
        if (!values.Remove(variableId))
            return false;
        Save(sceneId, values);
        return true;
    }

    internal void Clear(string sceneId) {
        if (TryDeleteFile(GetPath(sceneId)))
            Changed?.Invoke(sceneId);
    }

    internal bool Prune(string sceneId, IReadOnlyCollection<SceneVariable> variables) {
        var values = Load(sceneId);
        if (values.Count == 0)
            return false;

        var valid = new Dictionary<Guid, DriverValueKind>(variables.Count);
        foreach (var variable in variables) {
            if (variable.IsExposed)
                valid[variable.Id] = variable.Kind;
        }

        var stale = new List<Guid>();
        foreach (var (id, value) in values) {
            if (!valid.TryGetValue(id, out var kind) || kind != value.Kind)
                stale.Add(id);
        }
        if (stale.Count == 0)
            return false;

        foreach (var id in stale)
            values.Remove(id);
        Save(sceneId, values);
        return true;
    }

    internal void Duplicate(string sourceId, string targetId) {
        var source = GetPath(sourceId);
        if (!File.Exists(source))
            return;
        try {
            var bytes = File.ReadAllBytes(source);
            Directory.CreateDirectory(_directory);
            WriteAtomic(GetPath(targetId), bytes);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort copy; duplicating the scene itself should not fail on missing override.
        }
    }

    internal void Delete(string sceneId) => TryDeleteFile(GetPath(sceneId));

    static void WriteAtomic(string path, byte[] bytes) {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        } finally {
            TryDeleteFile(temp);
        }
    }

    static bool TryDeleteFile(string path) {
        try {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return false;
        }
    }
}
