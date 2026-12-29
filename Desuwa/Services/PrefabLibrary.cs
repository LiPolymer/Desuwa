using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Threading;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

internal sealed record PrefabIndexRow(Guid Id, string Name, string Kind, string? Description, DateTimeOffset UpdatedAt);

/// <summary>
/// Manages a directory of <c>.prefab.json</c> files under <c>&lt;baseDirectory&gt;/prefabs/</c>.
/// Used both for the global user library and for per-scene asset bundles.
/// </summary>
internal sealed class PrefabLibrary {
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly ILogger _log = AppLogging.CreateLogger<PrefabLibrary>();
    readonly string _directory;
    readonly string _indexPath;
    readonly PrefabSerializer _serializer;
    readonly object _gate = new();
    List<PrefabIndexRow> _rows = [];

    internal PluginRegistry Registry { get; }
    internal string Root => _directory;
    internal PrefabSerializer Serializer => _serializer;

    internal event Action<Guid>? Changed;
    internal event Action? ListChanged;

    internal PrefabLibrary(string baseDirectory, PluginRegistry registry) {
        _directory = Path.Combine(Path.GetFullPath(baseDirectory), "prefabs");
        _indexPath = Path.Combine(_directory, "index.json");
        Registry = registry;
        _serializer = new PrefabSerializer(registry);
        LoadIndex();
        _log.LogDebug("Loaded prefab library ({Count} prefab(s)) from '{Directory}'.", _rows.Count, _directory);
    }

    internal string GetPath(Guid id) => Path.Combine(_directory, $"{id:D}{PrefabSerializer.FileExtension}");

    internal IReadOnlyList<PrefabIndexRow> List() {
        lock (_gate)
            return _rows.ToArray();
    }

    internal PrefabIndexRow? FindMeta(Guid id) {
        lock (_gate)
            return _rows.FirstOrDefault(r => r.Id == id);
    }

    internal bool Exists(Guid id) => FindMeta(id) != null && File.Exists(GetPath(id));

    internal byte[]? ReadRawBytes(Guid id) {
        var path = GetPath(id);
        try {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    internal PrefabDocument? Load(Guid id, PrefabSerializer? reader = null) {
        var bytes = ReadRawBytes(id);
        if (bytes == null)
            return null;
        try {
            var doc = (reader ?? _serializer).Deserialize(bytes);
            return doc.Id == id ? doc : null;
        } catch (JsonException ex) {
            _log.LogWarning(ex, "Failed to deserialize prefab '{PrefabId}'.", id);
            return null;
        }
    }

    internal void Save(PrefabDocument document) {
        var updated = document with { UpdatedAt = DateTimeOffset.UtcNow };
        var bytes = _serializer.Serialize(updated);
        SaveRaw(updated.Id, updated.Name, updated.Kind, bytes, updated.Description, updated.UpdatedAt!.Value);
    }

    internal void SaveRaw(Guid id, string name, PrefabKind kind, byte[] bytes, string? description = null, DateTimeOffset? updatedAt = null) {
        if (Registry.FindPrefab(id) != null)
            throw new InvalidDataException("插件预置只读，请另存为新预置。");
        Directory.CreateDirectory(_directory);
        WriteAtomic(GetPath(id), bytes);
        var row = new PrefabIndexRow(id, name.Trim(), PrefabSerializer.KindName(kind),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            updatedAt ?? DateTimeOffset.UtcNow);
        lock (_gate) {
            var index = _rows.FindIndex(r => r.Id == id);
            if (index >= 0)
                _rows[index] = row;
            else
                _rows.Insert(0, row);
            SaveIndexLocked();
        }
        RaiseChanged(id);
        _log.LogInformation("Saved prefab '{Name}' ({Id}, {Kind}).", row.Name, id, row.Kind);
    }

    internal void Rename(Guid id, string newName) {
        if (string.IsNullOrWhiteSpace(newName))
            throw new ArgumentException("预置名称不能为空。", nameof(newName));
        var doc = Load(id) ?? throw new KeyNotFoundException($"找不到预置：{id}");
        Save(doc with { Name = newName.Trim() });
    }

    internal bool Delete(Guid id) {
        if (Registry.FindPrefab(id) != null)
            return false;
        bool removed;
        lock (_gate) {
            var index = _rows.FindIndex(r => r.Id == id);
            if (index < 0)
                return false;
            _rows.RemoveAt(index);
            SaveIndexLocked();
            removed = true;
        }
        TryDeleteFile(GetPath(id));
        if (removed) {
            _log.LogInformation("Deleted prefab '{PrefabId}'.", id);
            RaiseChanged(id);
        }
        return removed;
    }

    void RaiseChanged(Guid id) {
        if (Changed == null && ListChanged == null)
            return;
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess()) {
            Changed?.Invoke(id);
            ListChanged?.Invoke();
            return;
        }
        Dispatcher.UIThread.Post(() => {
            Changed?.Invoke(id);
            ListChanged?.Invoke();
        });
    }

    void LoadIndex() {
        lock (_gate) {
            _rows.Clear();
            try {
                if (!File.Exists(_indexPath))
                    return;
                var items = JsonSerializer.Deserialize<List<PrefabIndexRow>>(File.ReadAllBytes(_indexPath), JsonOptions);
                if (items == null)
                    return;
                var seen = new HashSet<Guid>();
                foreach (var item in items) {
                    if (item == null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name) || !seen.Add(item.Id))
                        continue;
                    if (Registry.FindPrefab(item.Id) == null && File.Exists(GetPath(item.Id)))
                        _rows.Add(item);
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
                // Start cleanly if index is unreadable.
            }
        }
    }

    void SaveIndexLocked() {
        Directory.CreateDirectory(_directory);
        WriteAtomic(_indexPath, JsonSerializer.SerializeToUtf8Bytes(_rows, JsonOptions));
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

    static void TryDeleteFile(string path) {
        try {
            if (File.Exists(path))
                File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort cleanup.
        }
    }
}
