using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

// Keep immutable references, never a deserialized scene. A recovered backup is also an input.
internal sealed class GalleryMetadata {
    readonly string _path;
    readonly (FileStamp Scene, FileStamp Backup) _stamp;
    readonly bool _live;
    readonly MediaReference[] _references;
    internal PresetMediaItemViewModel[] Items { get; }

    GalleryMetadata(string path, (FileStamp, FileStamp) stamp, bool live, MediaReference[] references, AssetLibrary assets) {
        _path = path;
        _stamp = stamp;
        _live = live;
        _references = references;
        Items = Array.ConvertAll(references, m => new PresetMediaItemViewModel(m, assets));
    }

    static (FileStamp, FileStamp) ReadStamp(string path) => (FileStamp.Read(path), FileStamp.Read(path + ".bak"));

    internal GalleryMetadata? Recheck(MediaReference[]? live, AssetLibrary assets) {
        var stamp = ReadStamp(_path);
        if (live == null && (_live || stamp != _stamp))
            return null;
        if (live == null && !Array.TrueForAll(_references, reference =>
                reference.Path == (assets.Resolve(reference.Source) ?? string.Empty)))
            return null;
        if (_live == (live != null) && stamp == _stamp && (live == null || live.AsSpan().SequenceEqual(_references))
            && Array.TrueForAll(Items, item => item.Reference.Missing == item.IsMissing &&
                item.FileName == assets.DisplayName(item.Reference.Source)))
            return this;
        return new GalleryMetadata(_path, stamp, live != null, live ?? _references, assets);
    }

    internal bool Matches(MediaReference[] references) => _live && references.AsSpan().SequenceEqual(_references);

    internal static GalleryMetadata Read(string path, SceneFile? file, MediaReference[]? live, AssetLibrary assets, PluginRegistry registry) =>
        new(path, ReadStamp(path), live != null, live ?? ReadFile(file!, registry, assets), assets);

    internal static MediaReference[] ReadFile(SceneFile file, PluginRegistry registry, AssetLibrary assets) {
        var document = file.Load(out _) ?? throw new IOException(file.Notice ?? "找不到场景文件。");
        return MediaReference.Collect(registry, document.Root, assets);
    }

    // Only visible covers need a complete album fingerprint, not a library-wide missing-file check.
    internal Task<CoverKey?> FingerprintAsync(string id, CancellationToken token) =>
        _references.Length == 0 ? Task.FromResult<CoverKey?>(null)
            : Task.Run<CoverKey?>(() => CoverCache.Identify(id, [], _references, token), token);
}

public sealed partial class GalleryViewModel {
    readonly AssetLibrary _assets;
    readonly WallpaperMedia _media;
    CancellationTokenSource? _operation;
    bool _visible;
    int _scan;
    int _indexedScan = -1;
    readonly Dictionary<ScenePresetItemViewModel, SceneObserver> _observers = [];
    bool NeedsMediaIndex => FilterIndex == 2 || !string.IsNullOrWhiteSpace(SearchText);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial string? Progress { get; private set; }
    public bool IsBusy => Progress != null;

    [RelayCommand]
    void CancelImport() => _operation?.Cancel();

    [RelayCommand]
    Task PickFilesAsync() => RunMediaOperation("选择壁纸文件…", async token => {
        var paths = await PickFiles(null);
        if (paths.Length != 0)
            await ConfirmImport(paths, token);
    });

    [RelayCommand]
    Task PickFolderAsync() => RunMediaOperation("选择图片文件夹…", async token => {
        var folder = await PickFolder();
        if (folder != null)
            await ConfirmImport([folder], token);
    });

    internal Task DropAsync(string[] paths) => RunMediaOperation("准备添加壁纸…", token => ConfirmImport(paths, token));

    async Task<string[]> PickFiles(FilePickerFileType? filter) {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = filter == null ? "添加壁纸" : "重新定位素材",
            AllowMultiple = filter == null,
            FileTypeFilter = filter == null ? _media.Filters : [filter]
        });
        try {
            return files.Select(file => file.TryGetLocalPath() ?? throw new IOException("仅支持本地文件。")).ToArray();
        } finally {
            foreach (var file in files)
                file.Dispose();
        }
    }

    async Task<string?> PickFolder() {
        var folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择图片文件夹" });
        using var folder = folders.FirstOrDefault();
        return folder?.TryGetLocalPath();
    }

    async Task ConfirmImport(string[] paths, CancellationToken token) {
        var source = _media.Identify(paths);
        Progress = string.Empty;
        var album = paths.Length > 1;
        var scene = source.Factory == null;
        var title = new TextBox { Text = source.Name, PlaceholderText = "壁纸名称", MaxLength = 128 };
        var copy = new CheckBox {
            Content = "复制到素材库", IsChecked = album, IsEnabled = !album, IsVisible = !scene
        };
        var description = scene ? "导入场景副本，保留其中的素材引用。"
            : album ? $"将 {paths.Length} 张图片复制到素材库并按选择顺序轮播。"
            : source.Factory!.Type.IsDirectory ? "默认跟随原文件夹更新。勾选后，仅复制当前的文件。"
            : "默认引用原文件。勾选后，移动或删除原文件不会影响壁纸。";
        var location = new TextBlock {
            Text = paths[0], IsVisible = !album, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.75
        };
        ToolTip.SetTip(location, paths[0]);
        var choice = await new FAContentDialog {
            Title = "添加壁纸",
            Content = new StackPanel {
                Spacing = 10,
                Children = {
                    new TextBlock { Text = "壁纸名称" }, title,
                    location,
                    copy, new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 13 }
                }
            },
            PrimaryButtonText = "添加并应用", SecondaryButtonText = "仅添加到库", CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Secondary
        }.ShowAsync(_owner);
        if (choice is not (FAContentDialogResult.Primary or FAContentDialogResult.Secondary))
            return;
        var name = string.IsNullOrWhiteSpace(title.Text) ? source.Name : title.Text.Trim();
        await AddAsync(source with { Name = name }, copy.IsChecked == true, choice == FAContentDialogResult.Primary, token);
    }

    internal void CreateFromAsset(AssetEntry entry) {
        var kind = _assets.Kind(entry);
        var factory = _library.Registry.FileScenes.FirstOrDefault(f => f.Type == kind?.Type)
            ?? throw new IOException("没有插件支持使用此素材创建壁纸。");
        if (_assets.Resolve(entry.Reference) is not { } path || !factory.Type.Exists(path))
            throw new IOException("素材文件缺失，无法创建壁纸。");
        var name = entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        var added = _library.Add(name, factory.Create(entry.Reference, name));
        ClearFilters();
        Refresh();
        NotifyLibraryChanged();
        SelectedPreset = _allPresets.First(p => p.Id == added.Id);
    }

    async Task AddAsync(WallpaperSource source, bool managed, bool apply, CancellationToken token) {
        Progress = managed ? "正在检查并复制素材…" : "正在检查壁纸…";
        token.ThrowIfCancellationRequested();
        var scene = source.Factory == null;
        ScenePresetInfo added;
        if (scene) {
            added = _library.Import(source.Paths[0], source.Name);
        } else {
            var document = await _media.CreateAsync(source, managed, token);
            token.ThrowIfCancellationRequested();
            added = _library.Add(source.Name, document);
        }
        Refresh();
        NotifyLibraryChanged();
        SelectedPreset = _allPresets.FirstOrDefault(p => p.Id == added.Id) ?? SelectedPreset;
        if (apply) {
            string[]? targets;
            if (_desktop.Displays.Count >= 2) {
                Progress = string.Empty;
                targets = await PickTargetDisplaysAsync(added.Id, added.Name);
                if (targets == null)
                    return;
                Progress = "正在应用壁纸…";
            } else {
                targets = _desktop.Displays.Count == 1 ? [_desktop.Displays[0].PersistentId] : [];
            }
            await ApplyToTargetsAsync(added.Id, targets, validated: !scene, enable: true, token);
        }
    }

    async Task ValidateMediaAsync(string id, CancellationToken token) {
        var references = LiveReferences(ActiveDocument(id));
        if (references == null) {
            var file = _library.OpenScene(id);
            references = await Task.Run(() => GalleryMetadata.ReadFile(file, _library.Registry, _assets), token);
        }
        foreach (var reference in references) {
            token.ThrowIfCancellationRequested();
            if (await Task.Run(() => reference.Missing, token))
                throw new IOException($"找不到素材，请先重新定位：{_assets.DisplayName(reference.Source)}");
            await reference.Type.ValidateAsync(reference.Path, token);
        }
    }

    async Task ApplyToTargetsAsync(
        string id,
        IReadOnlyList<string> targetPersistentIds,
        bool validated,
        bool enable,
        CancellationToken token) {
        if (!validated)
            await ValidateMediaAsync(id, token);
        token.ThrowIfCancellationRequested();
        bool applied = targetPersistentIds.Count > 0
            ? _desktop.AssignDisplays(targetPersistentIds, id, enable)
            : _desktop.SwitchScene(id, enable);
        if (!applied)
            Notice = _desktop.Notice ?? "未能启用壁纸，已保留原有设置。";
    }

    [RelayCommand]
    Task RelocateAsync(ScenePresetItemViewModel item) => item.MissingMedia is { } missing
        ? RunMediaOperation("正在重新定位素材…", token => RelocateCoreAsync(item, missing, token))
        : Task.CompletedTask;

    [RelayCommand]
    Task RelocateMediaItemAsync(PresetMediaItemViewModel mediaItem) =>
        SelectedPreset is { } item && mediaItem.IsMissing
            ? RunMediaOperation("正在重新定位素材…", token => RelocateCoreAsync(item, mediaItem.Reference, token))
            : Task.CompletedTask;

    async Task RelocateCoreAsync(ScenePresetItemViewModel item, MediaReference missing, CancellationToken token) {
        var path = missing.Type.IsDirectory ? await PickFolder()
            : (await PickFiles(missing.Type.Filter)).FirstOrDefault();
        if (path == null)
            return;
        if (!missing.Type.Accepts(path))
            throw new IOException("请选择相同类型的素材。");
        FileReference replacement;
        if (_assets.IsManaged(missing.Source)) {
            replacement = await AssetImport.ImportAsync(_assets, path, missing.Type, token);
        } else {
            await missing.Type.ValidateAsync(path, token);
            replacement = new FileReference.External(path);
        }
        token.ThrowIfCancellationRequested();

        var activeStorage = _desktop.GetActiveStorage(item.Id);
        var active = activeStorage != null;
        var file = active ? null : _library.OpenScene(item.Id);
        var document = active ? activeStorage!.Document : file!.Load(out _);
        if (document == null || (active ? activeStorage!.IsReadOnly : file!.IsReadOnly))
            throw new IOException("场景不可写，无法重新定位素材。");

        InvalidateMedia(item);
        // Restoring the same entry won't trigger a model change in a failed live view.
        if (active && missing.Source == replacement) {
            if (!_desktop.ReloadScene(item.Id))
                Notice = _desktop.Notice;
            return;
        }
        if (!missing.Replace(_library.Registry, document.Root, replacement))
            throw new IOException("场景中的素材已更改，请重新选择。");
        if (active) {
            if (!EnsureSaved(item.Id))
                return;
        } else {
            file!.SaveDocument(document);
        }
        _library.Touch(item.Id);
        Refresh();
        NotifyLibraryChanged();
    }

    async Task RunMediaOperation(string progress, Func<CancellationToken, Task> action) {
        if (IsBusy)
            return;
        _scan++;
        _previews.StopPreview();
        Notice = null;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        Progress = progress;
        try {
            await action(operation.Token);
        } catch (OperationCanceledException) when (operation.IsCancellationRequested) {
            Notice = "操作已取消。";
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
                                     or InvalidOperationException or NotSupportedException or ArgumentException) {
            Notice = ex.Message;
        } finally {
            _operation = null;
            Progress = null;
            RefreshMedia();
        }
    }

    internal void SetGalleryVisible(bool visible) {
        if (_visible == visible)
            return;
        _visible = visible;
        if (visible) {
            _owner.Activated += OnActivated;
            _owner.Deactivated += OnDeactivated;
            _owner.PropertyChanged += OnWindowChanged;
            Refresh();
        } else {
            _owner.Activated -= OnActivated;
            _owner.Deactivated -= OnDeactivated;
            _owner.PropertyChanged -= OnWindowChanged;
            StopObservingMedia();
            RefreshMedia();
        }
        UpdateVisibility();
    }

    void OnWindowChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == Window.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateVisibility();
    }

    void UpdateVisibility() =>
        _previews.SetVisible(_visible && _owner.IsVisible && _owner.WindowState != WindowState.Minimized);

    void OnDeactivated(object? sender, EventArgs e) => _previews.StopPreview();

    void OnActivated(object? sender, EventArgs e) => RefreshMedia();

    SceneDocument? ActiveDocument(string id) =>
        _desktop.GetActiveStorage(id) is { IsUnavailable: false } storage ? storage.Document : null;

    MediaReference[]? LiveReferences(SceneDocument? document) =>
        document == null ? null : MediaReference.Collect(_library.Registry, document.Root, _assets);

    void StopObservingMedia() {
        foreach (var observer in _observers.Values)
            observer.Dispose();
        _observers.Clear();
    }

    void RefreshMedia() {
        _scan++;
        if (!_visible || IsBusy)
            return;
        if (SelectedPreset is { } selected)
            _ = CheckMediaAsync(selected);
        // Each cover requests its own item only while inside the effective viewport.
        if (_previews.Visible)
            _previews.Invalidate();
        IndexMedia();
    }

    async void InvalidateMedia(ScenePresetItemViewModel item) {
        item.MediaRevision++;
        item.MediaCheck = null;
        item.Metadata = null;
        if (!NeedsMediaIndex)
            _indexedScan = -1;
        if (!_visible || item.Removed)
            return;
        _previews.Invalidate(item.Id);
        if (item.IsSelected || NeedsMediaIndex) {
            if (await CheckMediaAsync(item) && NeedsMediaIndex)
                ApplyView();
        }
    }

    // Search and the missing filter must discover matches outside the realized grid.
    async void IndexMedia() {
        if (!_visible || IsBusy || !NeedsMediaIndex || _indexedScan == _scan)
            return;
        var generation = _indexedScan = _scan;
        for (int i = 0; i < _allPresets.Count; i++) {
            await CheckMediaAsync(_allPresets[i]);
            if (generation != _scan)
                return;
            if (!NeedsMediaIndex) {
                _indexedScan = -1;
                return;
            }
        }
        ApplyView();
    }

    internal Task<bool> CheckMediaAsync(ScenePresetItemViewModel item) {
        if (!_visible || IsBusy || item.Removed)
            return Task.FromResult(false);
        if (item.MediaScan == _scan && item.MediaCheck != null)
            return item.MediaCheck;
        item.MediaScan = _scan;
        return item.MediaCheck = InspectMediaAsync(item, _scan, item.MediaRevision);
    }

    void ObserveMedia(ScenePresetItemViewModel item, SceneDocument document) {
        if (!_observers.TryGetValue(item, out var observer)) {
            observer = new SceneObserver(document, () => {
                // Moving a layer does not change its media. Wait for the save to refresh its cover.
                if (item.MediaCheck is { IsCompletedSuccessfully: true } && item.Metadata?.Matches(LiveReferences(document)!) == true)
                    _observers[item].Arm();
                else
                    InvalidateMedia(item);
            });
            _observers.Add(item, observer);
        }
        observer.Arm();
    }

    async Task<bool> InspectMediaAsync(ScenePresetItemViewModel item, int generation, int revision) {
        bool Current() => generation == _scan && revision == item.MediaRevision && !item.Removed;
        GalleryMetadata? metadata = null;
        string? error = null;
        try {
            var document = ActiveDocument(item.Id);
            if (document != null)
                ObserveMedia(item, document);
            var live = LiveReferences(document);
            if (item.Metadata is { } cached)
                metadata = await Task.Run(() => cached.Recheck(live, _assets));
            if (metadata == null && Current()) {
                var path = _library.GetScenePath(item.Id);
                var file = live == null ? _library.OpenScene(item.Id) : null;
                metadata = await Task.Run(() => GalleryMetadata.Read(path, file, live, _assets, _library.Registry));
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException
                                     or InvalidDataException or NotSupportedException) {
            error = ex.Message;
        }
        if (!Current())
            return false;
        item.SetMediaItems(metadata, error);
        return true;
    }
}
