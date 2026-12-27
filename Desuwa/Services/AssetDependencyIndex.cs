using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed record AssetUse(string SceneId, string SceneName, string ElementName, Guid ElementId, string SlotName);
internal sealed record ExternalUse(string Path, FileSlotType Type, IReadOnlyList<AssetUse> Uses);

// Preset IDs identify owners: two copies can have the same embedded document ID.
// A live document shadows the disk copy for display, never for removal checks.
internal sealed class AssetDependencyIndex(SceneLibrary scenes, AssetLibrary assets, DesktopService desktop) {
    sealed record Disk(FileStamp Stamp, SceneDependencies? Current, bool Incomplete);
    sealed record Watch(SceneDocument Document, SceneObserver Observer);
    readonly Dictionary<string, Watch> _watches = [];
    readonly Dictionary<AssetId, List<AssetUse>> _incoming = [];
    readonly Dictionary<AssetId, int> _owners = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly SemaphoreSlim _scan = new(1, 1);
    Dictionary<string, Disk> _disk = [];
    CancellationTokenSource? _active;

    internal event Action? Changed;
    internal bool IsComplete { get; private set; }
    internal string? Notice { get; private set; }
    internal IReadOnlyList<ExternalUse> External { get; private set; } = [];
    internal int? OwnerCount(AssetId id) => _owners.TryGetValue(id, out int count) ? count : IsComplete ? 0 : null;
    internal IReadOnlyList<AssetUse> Uses(AssetId id) => _incoming.TryGetValue(id, out var uses) ? uses : [];

    internal void Start() {
        if (_active != null)
            return;
        _active = new();
        _timer.Tick += OnTick;
        scenes.Changed += Queue;
        desktop.ActiveSceneChanged += Queue;
        desktop.SceneSaved += Saved;
        RefreshVisible();
    }

    internal void Stop() {
        if (_active == null)
            return;
        _active.Cancel();
        _active.Dispose();
        _active = null;
        _timer.Stop();
        _timer.Tick -= OnTick;
        scenes.Changed -= Queue;
        desktop.ActiveSceneChanged -= Queue;
        desktop.SceneSaved -= Saved;
        foreach (var watch in _watches.Values)
            watch.Observer.Dispose();
        _watches.Clear();
    }

    void Saved(string id) => Queue();
    void Queue() => _timer.Start();
    void OnTick(object? sender, EventArgs e) => RefreshVisible();

    async void RefreshVisible() {
        var token = _active!.Token;
        try {
            await RefreshAsync(token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal Task RefreshAsync(CancellationToken token) => ScanAsync(null, token);

    // Only deletion needs a forced reread, structural validation and backup protection.
    async Task ScanAsync(HashSet<AssetId>? protectedIds, CancellationToken token) {
        await _scan.WaitAsync(token);
        try {
            _timer.Stop();
            var presets = scenes.Presets;
            var disk = await Task.Run(() => {
                var result = new Dictionary<string, Disk>(presets.Count);
                foreach (var preset in presets) {
                    token.ThrowIfCancellationRequested();
                    result.Add(preset.Id, ReadDisk(preset.Id, protectedIds));
                }
                return result;
            }, token);
            token.ThrowIfCancellationRequested();
            if (presets != scenes.Presets) {
                if (protectedIds != null)
                    throw new IOException("壁纸库发生变化，请重新确认移除。");
                if (_active != null)
                    Queue();
                return;
            }
            _disk = disk;
            Rebuild(presets, protectedIds);
        } finally {
            _scan.Release();
        }
    }

    Disk ReadDisk(string id, HashSet<AssetId>? protectedIds) {
        SceneDependencies? current = null;
        bool incomplete = false;
        FileStamp stamp = default;
        try {
            var path = scenes.ScenePath(id);
            stamp = FileStamp.Read(path);
            if (protectedIds == null && _disk.TryGetValue(id, out var cached) && !cached.Incomplete && cached.Stamp == stamp)
                return cached;
            try {
                current = Read(path);
                incomplete = current.Incomplete;
            } catch (Exception ex) when (IsReadError(ex)) {
                incomplete = true;
            }
            if (current == null || protectedIds != null) {
                try {
                    var backup = Read(path + ".bak");
                    current ??= backup;
                    incomplete |= backup.Incomplete;
                } catch (FileNotFoundException) { }
            }
        } catch (Exception ex) when (IsReadError(ex)) {
            incomplete = true;
        }
        return new Disk(stamp, current, incomplete);

        SceneDependencies Read(string path) {
            var bytes = File.ReadAllBytes(path);
            var usage = SceneDependencies.Read(scenes.Registry, bytes);
            if (protectedIds != null) {
                new SceneSerializer(scenes.Registry).Deserialize(bytes);
                foreach (var (asset, _) in usage.Managed)
                    protectedIds.Add(asset);
            }
            return usage;
        }
    }

    static bool IsReadError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or InvalidOperationException or InvalidDataException or KeyNotFoundException or FormatException or ArgumentException or NotSupportedException;

    void Rebuild(IReadOnlyList<ScenePresetInfo> presets, HashSet<AssetId>? protectedIds) {
        foreach (var (id, watch) in _watches.ToArray()) {
            if (!_disk.ContainsKey(id) || watch.Document != desktop.GetActiveStorage(id)?.Document) {
                watch.Observer.Dispose();
                _watches.Remove(id);
            }
        }
        _incoming.Clear();
        _owners.Clear();
        var external = new Dictionary<(string Path, FileSlotType Type), List<AssetUse>>();
        bool complete = assets.IsComplete && scenes.RecoveryNotice == null;
        foreach (var preset in presets) {
            var disk = _disk[preset.Id];
            var usage = disk.Current;
            complete &= !disk.Incomplete;
            if (desktop.GetActiveStorage(preset.Id) is { IsUnavailable: false } storage) {
                if (_active != null) {
                    if (!_watches.TryGetValue(preset.Id, out var watch)) {
                        watch = new Watch(storage.Document, new SceneObserver(storage.Document, Queue));
                        _watches.Add(preset.Id, watch);
                    }
                    watch.Observer.Arm();
                }
                try {
                    usage = SceneDependencies.Live(scenes.Registry, storage.Document);
                } catch (Exception ex) when (IsReadError(ex)) {
                    complete = false;
                }
            }
            if (usage == null)
                continue;
            complete &= !usage.Incomplete;
            foreach (var (id, site) in usage.Managed) {
                if (!_incoming.TryGetValue(id, out var uses))
                    _incoming.Add(id, uses = []);
                if (uses.Count == 0 || uses[^1].SceneId != preset.Id)
                    _owners[id] = _owners.GetValueOrDefault(id) + 1;
                uses.Add(Use(site));
                protectedIds?.Add(id);
            }
            foreach (var (type, path, site) in usage.External) {
                if (!external.TryGetValue((path, type), out var uses))
                    external.Add((path, type), uses = []);
                uses.Add(Use(site));
            }
            AssetUse Use(SceneDependencies.Site site) => new(preset.Id, preset.Name, site.Name, site.ElementId, site.Slot);
        }
        External = external.Select(p => new ExternalUse(p.Key.Path, p.Key.Type, p.Value)).ToArray();
        IsComplete = complete;
        Notice = complete ? null : "部分场景、备份或素材索引无法完整读取。仅显示已知引用，暂不能判定未使用或移除素材。";
        Changed?.Invoke();
    }

    internal async Task RemoveAsync(IReadOnlyCollection<AssetId> ids, CancellationToken token) {
        var versions = scenes.Presets.Select(p => desktop.GetActiveStorage(p.Id))
            .Where(s => s != null).Select(s => (Storage: s!, Revision: s!.SavedRevision)).ToArray();
        EnsureIdle();
        HashSet<AssetId> protectedIds = [];
        await ScanAsync(protectedIds, token);
        if (!IsComplete)
            throw new IOException(Notice);
        if (ids.Any(protectedIds.Contains))
            throw new IOException("所选素材仍被壁纸、未保存的修改或恢复备份引用，不能移除。");
        EnsureIdle();
        await assets.RemoveAsync(ids, token);

        void EnsureIdle() {
            if (versions.Any(v => v.Storage.IsSaving || v.Storage.SavedRevision != v.Revision) ||
                scenes.Presets.Any(p => desktop.GetActiveStorage(p.Id)?.IsSaving == true))
                throw new IOException("正在保存壁纸，请在保存完成后重试。");
        }
    }

    static async Task<Action<FileSlot>> ManageSourceAsync(AssetLibrary library, string path, FileSlotType type, CancellationToken token) {
        if (type.MemberType is { } member) {
            var files = await Task.Run(() => type.Scan(path), token);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var snapshot = await AssetImport.SnapshotAsync(library, files, member, name.Length == 0 ? member.Name : name, token);
            return slot => slot.Freeze(snapshot);
        }
        var reference = await AssetImport.ImportAsync(library, path, type, token);
        return slot => slot.Set(reference);
    }

    internal static async Task<int> ManageSceneExternalAsync(SceneLibrary scenes, AssetLibrary assets,
        DesktopService desktop, string presetId, CancellationToken token) {
        var storage = desktop.GetActiveStorage(presetId);
        var file = storage == null ? scenes.OpenScene(presetId) : null;
        var document = storage?.Document ?? file!.Load(out _);
        if (document == null || storage?.IsReadOnly == true || file?.IsReadOnly == true)
            throw new IOException("壁纸不可写，无法替换外部引用。");
        var pending = new Dictionary<(FileSlotType Type, string Path), Action<FileSlot>>();
        scenes.Registry.VisitFiles(document, slot => {
            if (slot.Value is FileReference.External ext && slot.Type.Exists(ext.Path))
                pending.TryAdd((slot.Type, ext.Path), null!);
        });
        if (pending.Count == 0)
            return 0;
        foreach (var key in pending.Keys.ToArray()) {
            token.ThrowIfCancellationRequested();
            pending[key] = await ManageSourceAsync(assets, key.Path, key.Type, token);
        }
        int changed = 0;
        scenes.Registry.VisitFiles(document, slot => {
            if (slot.Value is FileReference.External ext &&
                pending.TryGetValue((slot.Type, ext.Path), out var replacement)) {
                replacement(slot);
                changed++;
            }
        });
        if (changed == 0)
            return 0;
        if (file != null)
            file.SaveDocument(document);
        else if (!desktop.FlushScene(presetId, out var failure))
            throw new IOException(failure);
        scenes.Touch(presetId);
        return pending.Count;
    }

    internal async Task ManageAsync(IReadOnlyCollection<ExternalUse> uses, CancellationToken token) {
        // Import before editing. Revisit current slots, never replay retained setters from a stale scan.
        var changes = new Dictionary<string, Dictionary<(Guid, FileSlotType, string), Action<FileSlot>>>();
        foreach (var file in uses) {
            var managed = await ManageSourceAsync(assets, file.Path, file.Type, token);
            foreach (var use in file.Uses) {
                if (!changes.TryGetValue(use.SceneId, out var replacements))
                    changes.Add(use.SceneId, replacements = []);
                replacements[(use.ElementId, file.Type, file.Path)] = managed;
            }
        }
        foreach (var (id, replacements) in changes) {
            token.ThrowIfCancellationRequested();
            var storage = desktop.GetActiveStorage(id);
            var file = storage == null ? scenes.OpenScene(id) : null;
            var document = storage?.Document ?? file!.Load(out _);
            if (document == null || storage?.IsReadOnly == true || file?.IsReadOnly == true)
                throw new IOException("壁纸不可写，无法替换外部引用。");
            int changed = 0;
            scenes.Registry.VisitFiles(document, slot => {
                if (slot.Value is FileReference.External source &&
                    replacements.TryGetValue((slot.ElementId, slot.Type, source.Path), out var replacement)) {
                    replacement(slot);
                    changed++;
                }
            });
            if (changed == 0)
                throw new IOException("壁纸引用已更改，请刷新后重新选择。");
            if (file != null)
                file.SaveDocument(document);
            else if (!desktop.FlushScene(id, out var failure))
                throw new IOException(failure);
            scenes.Touch(id);
        }
        await RefreshAsync(token);
    }
}
