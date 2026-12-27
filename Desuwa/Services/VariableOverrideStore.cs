using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

/// <summary>
/// Persists per-scene exposed variable overrides outside scene.json under
/// <c>scenes/overrides/&lt;sceneId&gt;.json</c> with an in-memory cache and debounced writes.
/// </summary>
internal sealed class VariableOverrideStore : IDisposable {
    const int CurrentSchemaVersion = 1;
    static readonly TimeSpan DefaultFlushDelay = TimeSpan.FromMilliseconds(250);
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 256 };

    // Lock ordering: always acquire _ioLock before _lock. Cache/UI operations only acquire _lock.
    readonly object _lock = new();
    readonly object _ioLock = new();
    readonly string _directory;
    readonly TimeSpan _flushDelay;
    readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    Timer? _flushTimer;
    bool _disposed;

    internal event Action<string>? Changed;
    internal event Action<string, Exception>? WriteFailed;

    internal VariableOverrideStore(string scenesDirectory) : this(scenesDirectory, DefaultFlushDelay) { }

    internal VariableOverrideStore(string scenesDirectory, TimeSpan flushDelay) {
        _directory = Path.Combine(Path.GetFullPath(scenesDirectory), "overrides");
        _flushDelay = flushDelay;
    }

    internal string GetPath(string sceneId) => Path.Combine(_directory, $"{sceneId}.json");

    internal byte[]? ReadRawBytes(string sceneId) {
        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            if (_dirty.Contains(sceneId)) {
                if (entry.Values.Count == 0)
                    return null;
                entry.RawBytes ??= Serialize(entry.Values);
                return (byte[])entry.RawBytes.Clone();
            }
            return entry.RawBytes is { } bytes ? (byte[])bytes.Clone() : null;
        }
    }

    internal Dictionary<Guid, ParameterValue> Load(string sceneId) {
        lock (_lock)
            return new Dictionary<Guid, ParameterValue>(GetOrLoadLocked(sceneId).Values);
    }

    internal void Save(string sceneId, IReadOnlyDictionary<Guid, ParameterValue> values) {
        if (values.Count == 0) {
            Clear(sceneId);
            return;
        }

        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            entry.Values.Clear();
            foreach (var (id, value) in values)
                entry.Values[id] = value;
            MarkDirtyLocked(sceneId, entry);
        }
        Changed?.Invoke(sceneId);
    }

    internal bool SetValue(string sceneId, Guid variableId, ParameterValue value) {
        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            if (entry.Values.TryGetValue(variableId, out var existing) && existing == value)
                return false;
            entry.Values[variableId] = value;
            MarkDirtyLocked(sceneId, entry);
        }
        Changed?.Invoke(sceneId);
        return true;
    }

    internal bool RemoveValue(string sceneId, Guid variableId) {
        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            if (!entry.Values.Remove(variableId))
                return false;
            MarkDirtyLocked(sceneId, entry);
        }
        Changed?.Invoke(sceneId);
        return true;
    }

    internal void Clear(string sceneId) {
        bool changed;
        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            changed = entry.Values.Count > 0 || entry.HasFile;
            if (changed) {
                entry.Values.Clear();
                MarkDirtyLocked(sceneId, entry);
            }
        }
        if (changed)
            Changed?.Invoke(sceneId);
    }

    internal bool Prune(string sceneId, IReadOnlyCollection<ExposedParameter> parameters) {
        bool pruned;
        lock (_lock) {
            var entry = GetOrLoadLocked(sceneId);
            if (entry.Values.Count == 0)
                return false;

            var valid = parameters.ToDictionary(parameter => parameter.Id);
            List<Guid>? stale = null;
            foreach (var (id, value) in entry.Values) {
                if (!valid.TryGetValue(id, out var parameter) || !parameter.Accepts(value))
                    (stale ??= []).Add(id);
            }
            if (stale == null)
                return false;

            foreach (var id in stale)
                entry.Values.Remove(id);
            MarkDirtyLocked(sceneId, entry);
            pruned = true;
        }
        if (pruned)
            Changed?.Invoke(sceneId);
        return pruned;
    }

    internal bool Flush() {
        List<(string SceneId, Exception Error)>? failures = null;
        lock (_ioLock) {
            string[] pending;
            lock (_lock) {
                if (_dirty.Count == 0)
                    return true;
                pending = _dirty.ToArray();
            }
            foreach (var sceneId in pending) {
                if (!FlushOneLocked(sceneId, out var error) && error != null)
                    (failures ??= []).Add((sceneId, error));
            }
        }
        if (failures != null) {
            foreach (var (sceneId, error) in failures)
                WriteFailed?.Invoke(sceneId, error);
            return false;
        }
        return true;
    }

    internal bool Flush(string sceneId) {
        Exception? error;
        bool ok;
        lock (_ioLock)
            ok = FlushOneLocked(sceneId, out error);
        if (!ok && error != null)
            WriteFailed?.Invoke(sceneId, error);
        return ok;
    }

    internal void Duplicate(string sourceId, string targetId) {
        lock (_ioLock) {
            byte[]? bytes = null;
            Dictionary<Guid, ParameterValue>? copiedValues = null;
            bool sourceLoaded;
            lock (_lock) {
                sourceLoaded = _cache.TryGetValue(sourceId, out var sourceEntry);
                if (sourceLoaded) {
                    if (sourceEntry!.Values.Count > 0) {
                        bytes = sourceEntry.RawBytes ?? Serialize(sourceEntry.Values);
                        sourceEntry.RawBytes = bytes;
                        copiedValues = new Dictionary<Guid, ParameterValue>(sourceEntry.Values);
                    } else if (!_dirty.Contains(sourceId) && sourceEntry.HasFile && sourceEntry.RawBytes is { } raw) {
                        bytes = raw;
                        copiedValues = new Dictionary<Guid, ParameterValue>();
                    }
                }
            }

            if (!sourceLoaded) {
                var source = GetPath(sourceId);
                if (!File.Exists(source))
                    return;
                try {
                    bytes = File.ReadAllBytes(source);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    return;
                }
            }

            if (bytes == null || bytes.Length == 0)
                return;

            try {
                Directory.CreateDirectory(_directory);
                WriteAtomic(GetPath(targetId), bytes);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Best-effort copy; duplicating the scene itself should not fail on missing override.
                return;
            }

            lock (_lock) {
                _dirty.Remove(targetId);
                if (copiedValues != null) {
                    _cache[targetId] = new CacheEntry(copiedValues, (byte[])bytes.Clone(), hasFile: true);
                } else {
                    _cache.Remove(targetId);
                }
            }
        }
    }

    internal void Delete(string sceneId) {
        lock (_ioLock) {
            lock (_lock) {
                _dirty.Remove(sceneId);
                _cache.Remove(sceneId);
            }
            TryDeleteFile(GetPath(sceneId));
        }
    }

    public void Dispose() {
        Timer? timer;
        lock (_lock) {
            if (_disposed)
                return;
            _disposed = true;
            timer = _flushTimer;
            _flushTimer = null;
        }
        timer?.Dispose();
        Flush();
    }

    CacheEntry GetOrLoadLocked(string sceneId) {
        if (_cache.TryGetValue(sceneId, out var existing))
            return existing;

        var entry = LoadFromDisk(GetPath(sceneId));
        _cache[sceneId] = entry;
        return entry;
    }

    void MarkDirtyLocked(string sceneId, CacheEntry entry) {
        entry.RawBytes = null;
        entry.Revision++;
        _dirty.Add(sceneId);
        if (_disposed)
            return;
        _flushTimer ??= new Timer(OnFlushTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _flushTimer.Change(_flushDelay, Timeout.InfiniteTimeSpan);
    }

    void OnFlushTimer(object? state) => Flush();

    bool FlushOneLocked(string sceneId, out Exception? error) {
        // Caller must hold _ioLock.
        error = null;
        byte[]? bytes;
        bool delete;
        long revision;
        lock (_lock) {
            if (!_dirty.Contains(sceneId) || !_cache.TryGetValue(sceneId, out var entry))
                return true;
            revision = entry.Revision;
            if (entry.Values.Count == 0) {
                bytes = null;
                delete = true;
            } else {
                bytes = entry.RawBytes ?? Serialize(entry.Values);
                entry.RawBytes = bytes;
                delete = false;
            }
        }

        try {
            if (delete) {
                TryDeleteFile(GetPath(sceneId));
            } else {
                Directory.CreateDirectory(_directory);
                WriteAtomic(GetPath(sceneId), bytes!);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            error = ex;
            return false;
        }

        lock (_lock) {
            if (_cache.TryGetValue(sceneId, out var entry) && entry.Revision == revision) {
                entry.HasFile = !delete;
                if (delete)
                    entry.RawBytes = null;
                _dirty.Remove(sceneId);
            }
        }
        return true;
    }

    static CacheEntry LoadFromDisk(string path) {
        byte[]? bytes;
        bool hasFile;
        try {
            if (File.Exists(path)) {
                bytes = File.ReadAllBytes(path);
                hasFile = true;
            } else {
                bytes = null;
                hasFile = false;
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            bytes = null;
            hasFile = false;
        }

        var values = new Dictionary<Guid, ParameterValue>();
        if (bytes is { Length: > 0 })
            DecodeInto(bytes, values);
        return new CacheEntry(values, bytes, hasFile);
    }

    static void DecodeInto(byte[] bytes, Dictionary<Guid, ParameterValue> result) {
        try {
            if (JsonNode.Parse(bytes, documentOptions: new() { MaxDepth = 256 }) is not JsonObject root)
                return;
            if (root["values"] is not JsonObject values)
                return;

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
                    result[id] = DriverCodec.DecodeOverride(kindName, valueNode);
                } catch (JsonException) {
                    // Ignore malformed or unknown entries rather than blocking scene load.
                }
            }
        } catch (JsonException) {
            // Corrupt override file falls back cleanly to defaults.
        }
    }

    static byte[] Serialize(IReadOnlyDictionary<Guid, ParameterValue> values) {
        var map = new JsonObject();
        foreach (var (id, value) in values)
            map[id.ToString("D")] = DriverCodec.EncodeOverride(value);

        var root = new JsonObject {
            ["schemaVersion"] = CurrentSchemaVersion,
            ["values"] = map
        };
        return JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
    }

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

    sealed class CacheEntry(Dictionary<Guid, ParameterValue> values, byte[]? rawBytes, bool hasFile) {
        internal Dictionary<Guid, ParameterValue> Values { get; } = values;
        internal byte[]? RawBytes { get; set; } = rawBytes;
        internal bool HasFile { get; set; } = hasFile;
        internal long Revision { get; set; }
    }
}
