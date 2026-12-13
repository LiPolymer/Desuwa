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
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

public sealed partial class GalleryViewModel {
    static readonly FilePickerFileType SceneFiles = new("Desuwa 场景") { Patterns = ["*.json"] };
    static readonly FilePickerFileType SupportedFiles = new("壁纸素材与场景") {
        Patterns = [.. MediaFiles.Images.Patterns!, .. MediaFiles.Videos.Patterns!, "*.json"]
    };
    readonly AssetStore _assets;
    readonly WallpaperMedia _media;
    CancellationTokenSource? _operation;
    bool _visible;
    int _scan;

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
            FileTypeFilter = filter == null ? [SupportedFiles, MediaFiles.Images, MediaFiles.Videos, SceneFiles] : [filter]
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
        var source = WallpaperSource.Identify(paths);
        Progress = string.Empty;
        var album = paths.Length > 1;
        var scene = source.Kind == MediaKind.Scene;
        var title = new TextBox { Text = source.Name, PlaceholderText = "壁纸名称", MaxLength = 128 };
        var copy = new CheckBox {
            Content = "复制到素材库", IsChecked = album, IsEnabled = !album, IsVisible = !scene
        };
        var description = scene ? "导入场景副本，保留其中的素材引用。"
            : album ? $"将 {paths.Length} 张图片复制到素材库并按选择顺序轮播。"
            : source.Kind == MediaKind.Folder ? "默认跟随原文件夹更新。勾选后，仅复制当前的图片。"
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

    async Task AddAsync(WallpaperSource source, bool managed, bool apply, CancellationToken token) {
        Progress = managed ? "正在检查并复制素材…" : "正在检查壁纸…";
        token.ThrowIfCancellationRequested();
        var scene = source.Kind == MediaKind.Scene;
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
        var references = await ReadMediaAsync(id);
        foreach (var reference in references.Distinct()) {
            token.ThrowIfCancellationRequested();
            if (await Task.Run(() => reference.Missing, token))
                throw new IOException($"找不到素材，请先重新定位：{reference.Path}");
            await _media.PrepareAsync(new WallpaperSource(reference.Kind, "", [reference.Path]), false, token);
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
        var path = missing.Kind == MediaKind.Folder ? await PickFolder()
            : (await PickFiles(missing.Kind == MediaKind.Video ? MediaFiles.Videos : MediaFiles.Images)).FirstOrDefault();
        if (path == null)
            return;
        var source = WallpaperSource.Identify([path]);
        if (source.Kind != missing.Kind)
            throw new IOException("请选择相同类型的素材。");
        var replacement = await _media.PrepareAsync(source, _assets.IsManaged(missing.Path), token);
        token.ThrowIfCancellationRequested();

        var activeStorage = _desktop.GetActiveStorage(item.Id);
        var active = activeStorage != null;
        var file = active ? null : _library.OpenScene(item.Id);
        var document = active ? activeStorage!.Document : file!.Load(out _);
        if (document == null || (active ? activeStorage!.IsReadOnly : file!.IsReadOnly))
            throw new IOException("场景不可写，无法重新定位素材。");

        // Restoring identical content can resolve to the same hash path. The live
        // media views saw a failed load and won't receive a path change in that case.
        if (active && missing.Path == replacement) {
            if (!_desktop.ReloadScene(item.Id))
                Notice = _desktop.Notice;
            return;
        }
        if (!missing.Replace(document.Root, replacement))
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
        } else {
            _owner.Activated -= OnActivated;
            _owner.Deactivated -= OnDeactivated;
            _owner.PropertyChanged -= OnWindowChanged;
        }
        UpdateVisibility();
        RefreshMedia();
    }

    void OnWindowChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == Window.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateVisibility();
    }

    void UpdateVisibility() =>
        _previews.SetVisible(_visible && _owner.IsVisible && _owner.WindowState != WindowState.Minimized);

    void OnDeactivated(object? sender, EventArgs e) => _previews.StopPreview();

    void OnActivated(object? sender, EventArgs e) {
        if (!IsBusy)
            _previews.Invalidate();
        RefreshMedia();
    }

    Task<MediaReference[]> ReadMediaAsync(string id) {
        if (_desktop.GetActiveStorage(id) is { IsUnavailable: false } storage)
            return Task.FromResult(MediaReference.Enumerate(storage.Document.Root).ToArray());
        var file = _library.OpenScene(id);
        return Task.Run(() => {
            var document = file.Load(out _) ?? throw new IOException(file.Notice ?? "找不到场景文件。");
            return MediaReference.Enumerate(document.Root).ToArray();
        });
    }

    // Only inspect the visible library. Never start a session, mount a view or decode a video for a status label.
    async void RefreshMedia() {
        var generation = ++_scan;
        if (!_visible || IsBusy)
            return;
        bool viewDirty = false;
        for (int i = 0; i < _allPresets.Count; i++) {
            var item = _allPresets[i];
            try {
                var media = await ReadMediaAsync(item.Id);
                var details = media.Length == 0
                    ? []
                    : await Task.Run(() => media.Distinct().Select(m =>
                        new PresetMediaItemViewModel(m, _assets.IsManaged(m.Path), m.Missing)).ToArray());
                if (generation != _scan)
                    return;
                var missing = details.FirstOrDefault(d => d.IsMissing)?.Reference;
                bool hadIssue = item.HasMediaIssue;
                item.MissingMedia = missing;
                item.CanRelocate = missing != null;
                item.HasMediaIssue = missing != null;
                item.SetMediaItems(details, error: null);
                item.MediaStatus = missing is { } lost ? $"缺少素材：{lost.Path}"
                    : details.Length switch {
                        0 => "纯场景（无外部素材）",
                        1 => details[0].StatusLabel,
                        _ => $"{details.Length} 项素材"
                    };
                if (hadIssue != item.HasMediaIssue || !string.IsNullOrWhiteSpace(SearchText))
                    viewDirty = true;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
                if (generation != _scan)
                    return;
                bool hadIssue = item.HasMediaIssue;
                item.MissingMedia = null;
                item.CanRelocate = false;
                item.HasMediaIssue = true;
                item.SetMediaItems([], error: ex.Message);
                item.MediaStatus = ex.Message;
                if (!hadIssue)
                    viewDirty = true;
            }
        }
        if (viewDirty && generation == _scan && (FilterIndex == 2 || !string.IsNullOrWhiteSpace(SearchText)))
            ApplyView();
    }
}
