using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

public sealed record ScenePresetInfo(string Id, string Name, DateTimeOffset UpdatedAt, bool IsFavorite = false) {
    public string? Author { get; init; }
    public string? Description { get; init; }
}

public sealed class SceneLibrary {
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly ILogger _log = AppLogging.CreateLogger<SceneLibrary>();
    readonly string _scenesDir;
    readonly string _indexPath;
    readonly SceneSerializer _serializer;
    ImmutableList<ScenePresetInfo> _presets = [];
    bool _preserveIndex;
    string? _indexReadError;

    internal string BaseDirectory { get; }
    internal PluginRegistry Registry { get; }
    internal VariableOverrideStore Overrides { get; }
    internal SceneBundleManager Bundles { get; }
    internal SceneCoverService Covers { get; }
    public IReadOnlyList<ScenePresetInfo> Presets => _presets;
    internal event Action? Changed;
    internal event Action<ScenePresetInfo>? MetadataChanged;
    public string? RecoveryNotice { get; private set; }

    public SceneLibrary(string baseDirectory, PluginRegistry registry) {
        BaseDirectory = Path.GetFullPath(baseDirectory);
        Registry = registry;
        _scenesDir = Path.Combine(BaseDirectory, "scenes");
        _indexPath = Path.Combine(_scenesDir, "library.json");
        _serializer = new SceneSerializer(registry);
        Overrides = new VariableOverrideStore(_scenesDir);
        Bundles = new SceneBundleManager(_scenesDir, registry);
        Covers = new SceneCoverService(this);
        Directory.CreateDirectory(_scenesDir);
        LoadIndex();
        if (RecoveryNotice != null)
            _log.LogWarning("Scene library recovery notice: {Notice}", RecoveryNotice);
        else
            _log.LogInformation("Loaded scene library ({Count} preset(s)).", _presets.Count);
        if (_presets.Count != 0 || RecoveryNotice != null)
            return;

        var legacy = Path.Combine(baseDirectory, "scene.json");
        if (File.Exists(legacy))
            Insert("默认壁纸", File.ReadAllBytes(legacy), 0, File.GetLastWriteTime(legacy));
        else
            CreateFromTemplate(SceneTemplate.GradientClock);
    }

    internal string ScenePath(string id) => Path.Combine(_scenesDir, $"{id}.json");

    public string GetScenePath(string id) => ScenePath(_presets[Find(id)].Id);

    int Find(string id) {
        var index = _presets.FindIndex(p => p.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"Unknown preset '{id}'.");
    }

    public ScenePresetInfo CreateFromTemplate(SceneTemplate template, string? name = null) {
        var (defaultName, document) = SceneTemplates.Create(template);
        return Add(string.IsNullOrWhiteSpace(name) ? defaultName : name.Trim(), document);
    }

    public ScenePresetInfo Import(string sourcePath, string? name = null) {
        var document = _serializer.Deserialize(File.ReadAllBytes(sourcePath));
        var title = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(sourcePath) : name.Trim();
        return Add(string.IsNullOrWhiteSpace(title) ? "导入的壁纸" : title, document);
    }

    internal SceneFile OpenScene(string id) => new(GetScenePath(id), _serializer);

    internal ScenePresetInfo Add(string name, SceneDocument document) =>
        Insert(NextName(name), _serializer.Serialize(document), 0, DateTimeOffset.Now);

    public ScenePresetInfo Duplicate(string sourceId) {
        var index = Find(sourceId);
        var source = _presets[index];
        var copy = InsertWithId(GenerateId(), NextName($"{source.Name} 副本"), ReadSnapshot(source.Id), index + 1,
            DateTimeOffset.Now, source.Author, source.Description);
        Overrides.Duplicate(source.Id, copy.Id);
        Bundles.Duplicate(source.Id, copy.Id);
        return copy;
    }

    public void Export(string id, string destinationPath) {
        var snapshot = ReadSnapshot(_presets[Find(id)].Id);
        WriteAtomic(destinationPath, snapshot);
    }

    internal static string GenerateId() => Guid.NewGuid().ToString("N")[..12];

    internal ScenePresetInfo ImportSnapshot(byte[] snapshot, string? name = null) {
        var title = string.IsNullOrWhiteSpace(name) ? "导入的壁纸" : name.Trim();
        return Insert(NextName(title), snapshot, 0, DateTimeOffset.Now);
    }

    internal ScenePresetInfo ImportSnapshotWithId(string id, byte[] snapshot, string? name = null,
        string? author = null, string? description = null) {
        var title = string.IsNullOrWhiteSpace(name) ? "导入的壁纸" : name.Trim();
        return InsertWithId(id, NextName(title), snapshot, 0, DateTimeOffset.Now, author, description);
    }

    internal byte[] ReadSnapshot(string id) {
        // Copy the same file the editor would open, including a recovered backup, without reserializing it.
        var file = new SceneFile(ScenePath(id), _serializer);
        file.Load(out var snapshot);
        return snapshot ?? throw new IOException(file.Notice ?? "找不到壁纸场景文件。");
    }

    ScenePresetInfo Insert(string name, byte[] snapshot, int index, DateTimeOffset updatedAt) =>
        InsertWithId(GenerateId(), name, snapshot, index, updatedAt);

    ScenePresetInfo InsertWithId(string id, string name, byte[] snapshot, int index, DateTimeOffset updatedAt,
        string? author = null, string? description = null) {
        var preset = new ScenePresetInfo(id, name, updatedAt) { Author = author, Description = description };
        var path = ScenePath(id);
        WriteAtomic(path, snapshot, overwrite: false);
        try {
            SaveIndex(_presets.Insert(index, preset));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            TryDeleteFile(path);
            throw;
        }
        _log.LogInformation("Added scene preset '{Name}' ({Id}).", preset.Name, preset.Id);
        return preset;
    }

    internal ScenePresetInfo GetPreset(string id) => _presets[Find(id)];

    internal void UpdateMetadata(string id, string name, string? author, string? description) {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("壁纸名称不能为空。", nameof(name));
        var index = Find(id);
        var updated = _presets[index] with {
            Name = name.Trim(), Author = author?.Trim(), Description = description?.Trim(), UpdatedAt = DateTimeOffset.Now
        };
        SaveIndex(_presets.SetItem(index, updated));
        MetadataChanged?.Invoke(updated);
    }

    public void Rename(string id, string newName) {
        if (string.IsNullOrWhiteSpace(newName))
            throw new ArgumentException("壁纸名称不能为空。", nameof(newName));
        var index = Find(id);
        SaveIndex(_presets.SetItem(index, _presets[index] with { Name = newName.Trim(), UpdatedAt = DateTimeOffset.Now }));
    }

    public void SetFavorite(string id, bool isFavorite) {
        var index = Find(id);
        var current = _presets[index];
        if (current.IsFavorite == isFavorite)
            return;
        SaveIndex(_presets.SetItem(index, current with { IsFavorite = isFavorite }));
    }

    public bool Delete(string id) {
        if (_presets.Count <= 1)
            return false;
        var index = _presets.FindIndex(p => p.Id == id);
        if (index < 0)
            return false;
        SaveIndex(_presets.RemoveAt(index));
        TryDeleteFile(ScenePath(id));
        TryDeleteFile(ScenePath(id) + ".bak");
        Overrides.Delete(id);
        Bundles.Delete(id);
        _log.LogInformation("Deleted scene preset '{Id}'.", id);
        return true;
    }

    public void Touch(string id) {
        var index = Find(id);
        SaveIndex(_presets.SetItem(index, _presets[index] with { UpdatedAt = DateTimeOffset.Now }));
    }

    void LoadIndex() {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try {
            var items = JsonSerializer.Deserialize<List<ScenePresetInfo?>>(File.ReadAllBytes(_indexPath), JsonOptions);
            if (items == null)
                _preserveIndex = true;
            else {
                foreach (var item in items) {
                    if (item == null || !IsSceneId(item.Id) || string.IsNullOrWhiteSpace(item.Name) || !ids.Add(item.Id)) {
                        _preserveIndex = true;
                        continue;
                    }
                    _presets = _presets.Add(item);
                }
                if (!_preserveIndex && _presets.Count != 0)
                    return;
            }
        } catch (FileNotFoundException) {
            // A missing index can mean first launch or a library whose scene files survived.
        } catch (JsonException) {
            _preserveIndex = true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // A locked index is not a corrupt index. Never replace it from a partial scan.
            _indexReadError = $"无法读取壁纸库索引，暂不能修改索引。请检查后重启：{ex.Message}";
        }

        // Validate surviving rows as well as orphaned files during recovery. A stale row
        // must not displace a usable scene as the startup fallback.
        var known = _presets;
        _presets = [];
        bool skipped = false;
        foreach (var preset in known) {
            var file = new SceneFile(ScenePath(preset.Id), _serializer);
            file.Load(out var snapshot);
            if (snapshot != null)
                _presets = _presets.Add(preset);
            else
                skipped = true;
        }
        foreach (var path in Directory.EnumerateFiles(_scenesDir, "*.json*")) {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileNameWithoutExtension(name);
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            var id = Path.GetFileNameWithoutExtension(name);
            if (!IsSceneId(id) || !ids.Add(id))
                continue;
            var file = new SceneFile(ScenePath(id), _serializer);
            file.Load(out var snapshot);
            if (snapshot == null) {
                skipped = true;
                continue;
            }
            _presets = _presets.Add(new ScenePresetInfo(id, $"恢复的壁纸 {id}", File.GetLastWriteTime(path)));
        }

        if (_indexReadError != null) {
            RecoveryNotice = _indexReadError;
            return;
        }
        if (!_preserveIndex && !skipped && _presets.Count == 0)
            return;

        RecoveryNotice = $"壁纸库索引异常，已找回 {_presets.Count} 个场景。原文件保留在：{_scenesDir}";
        if (_presets.Count > 0 && !skipped) {
            try {
                SaveIndex(_presets);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                RecoveryNotice += $"。重建索引失败：{ex.Message}";
            }
        }
    }

    // Managed scene names are generated as the first 12 hexadecimal digits of a GUID.
    internal static bool IsSceneId(string? id) => id is { Length: 12 } && id.All(char.IsAsciiHexDigit);

    void SaveIndex(ImmutableList<ScenePresetInfo> presets) {
        if (_indexReadError != null)
            throw new IOException(_indexReadError);
        var backup = _preserveIndex ? $"{_indexPath}.corrupt-{Guid.NewGuid():N}" : null;
        WriteAtomic(_indexPath, JsonSerializer.SerializeToUtf8Bytes(presets, JsonOptions), backup: backup);
        _preserveIndex = false;
        _presets = presets;
        Changed?.Invoke();
    }

    internal static void WriteAtomic(string path, byte[] bytes, bool overwrite = true, string? backup = null) {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try {
            File.WriteAllBytes(temp, bytes);
            if (backup != null)
                File.Replace(temp, path, backup);
            else
                File.Move(temp, path, overwrite);
        } finally {
            TryDeleteFile(temp);
        }
    }

    string NextName(string baseName) {
        var existing = _presets.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(baseName))
            return baseName;
        for (int i = 2; ; i++) {
            var candidate = $"{baseName} {i}";
            if (!existing.Contains(candidate))
                return candidate;
        }
    }

    static void TryDeleteFile(string path) {
        try {
            File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort cleanup.
        }
    }
}
