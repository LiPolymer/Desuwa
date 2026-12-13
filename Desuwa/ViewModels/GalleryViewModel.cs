using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

public sealed partial class ScenePresetItemViewModel : ViewModelBase {
    public string Id { get; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial DateTimeOffset UpdatedAt { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool CanDelete { get; set; }
    [ObservableProperty] public partial string ApplyLabel { get; set; } = "应用";
    [ObservableProperty] public partial string? MediaStatus { get; internal set; }
    [ObservableProperty] public partial bool CanRelocate { get; internal set; }
    internal MediaReference? MissingMedia { get; set; }

    public string UpdatedText => $"更新于 {UpdatedAt:yyyy-MM-dd HH:mm}";

    internal GalleryPreviews Previews { get; }

    internal ScenePresetItemViewModel(ScenePresetInfo info, GalleryPreviews previews) {
        Previews = previews;
        Id = info.Id;
        Name = info.Name;
        UpdatedAt = info.UpdatedAt;
    }

    partial void OnUpdatedAtChanged(DateTimeOffset value) => OnPropertyChanged(nameof(UpdatedText));
}

public sealed partial class GalleryViewModel : ViewModelBase, IDisposable {
    readonly DesktopService _desktop;
    readonly SceneLibrary _library;
    readonly Window _owner;
    readonly GalleryPreviews _previews;
    ScenePersistence _observedStorage;

    public ObservableCollection<ScenePresetItemViewModel> Presets { get; } = [];
    [ObservableProperty] public partial string? Notice { get; private set; }

    internal GalleryViewModel(DesktopService desktop, SceneLibrary library, Window owner, AssetStore assets) {
        _assets = assets;
        _media = new WallpaperMedia(assets);
        _desktop = desktop;
        _library = library;
        _owner = owner;
        _previews = new GalleryPreviews(library);
        _observedStorage = desktop.Storage;
        _observedStorage.Saved += OnSceneSaved;
        Notice = library.RecoveryNotice;
        _desktop.ActiveSceneChanged += Refresh;
        _desktop.PropertyChanged += OnDesktopPropertyChanged;
        Refresh();
    }

    void OnSceneSaved() {
        if (_visible)
            _previews.Invalidate(_desktop.ActiveSceneId);
    }

    void OnDesktopPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(DesktopService.IsEnabled) or nameof(DesktopService.CanEdit))
            RefreshActionLabels();
        else if (e.PropertyName == nameof(DesktopService.Storage)) {
            _observedStorage.Saved -= OnSceneSaved;
            _observedStorage = _desktop.Storage;
            _observedStorage.Saved += OnSceneSaved;
        }
    }

    void Refresh() {
        Presets.Clear();
        bool canDelete = _library.Presets.Count > 1;
        foreach (var preset in _library.Presets) {
            var item = new ScenePresetItemViewModel(preset, _previews) {
                IsActive = preset.Id == _desktop.ActiveSceneId,
                CanDelete = canDelete
            };
            UpdateItemLabel(item);
            Presets.Add(item);
        }
        RefreshMedia();
    }

    void RefreshActionLabels() {
        foreach (var item in Presets)
            UpdateItemLabel(item);
    }

    void UpdateItemLabel(ScenePresetItemViewModel item) {
        item.ApplyLabel = item.IsActive && _desktop.IsEnabled
            ? (_desktop.CanEdit ? "编辑壁纸" : "使用中")
            : "应用";
    }

    [RelayCommand]
    void CreateTemplate(SceneTemplate template) {
        Notice = null;
        try {
            _library.CreateFromTemplate(template);
            Refresh();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"创建壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task ApplyOrEditAsync(ScenePresetItemViewModel item) {
        Notice = null;
        if (item.Id == _desktop.ActiveSceneId && _desktop.IsEnabled) {
            if (_desktop.CanEdit)
                _desktop.EditDesktop();
            return;
        }
        await RunMediaOperation("正在检查素材…", token => ApplyAsync(item.Id, false, token));
    }

    bool EnsureSaved(string id) {
        if (_desktop.ActiveSceneId != id || _desktop.Storage.Flush())
            return true;
        Notice = _desktop.Storage.Failure;
        return false;
    }

    [RelayCommand]
    void DuplicatePreset(ScenePresetItemViewModel item) {
        Notice = null;
        if (!EnsureSaved(item.Id))
            return;
        try {
            _library.Duplicate(item.Id);
            Refresh();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"复制壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task RenamePresetAsync(ScenePresetItemViewModel item) {
        Notice = null;
        var input = new TextBox { Text = item.Name, PlaceholderText = "输入壁纸名称" };
        var result = await new FAContentDialog {
            Title = "重命名壁纸",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(_owner);
        if (result != FAContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text))
            return;
        try {
            _library.Rename(item.Id, input.Text);
            Refresh();
        } catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) {
            Notice = $"重命名失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task DeletePresetAsync(ScenePresetItemViewModel item) {
        if (_library.Presets.Count <= 1)
            return;
        Notice = null;
        var result = await new FAContentDialog {
            Title = "删除壁纸",
            Content = $"确定要删除“{item.Name}”吗？此操作无法撤销。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(_owner);
        if (result != FAContentDialogResult.Primary)
            return;

        if (_desktop.ActiveSceneId == item.Id) {
            var fallback = _library.Presets.FirstOrDefault(p => p.Id != item.Id);
            if (fallback == null)
                return;
            await RunMediaOperation("正在切换壁纸…", token => ApplyAsync(fallback.Id, false, token, enable: false));
            if (_desktop.ActiveSceneId != fallback.Id)
                return;
        }
        try {
            if (_library.Delete(item.Id)) {
                Refresh();
                await _previews.RemoveAsync(item.Id);
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Notice = $"删除壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task ExportPresetAsync(ScenePresetItemViewModel item) {
        Notice = null;
        try {
            using var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = "导出壁纸场景",
                SuggestedFileName = $"{item.Name}.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("Desuwa 场景") { Patterns = ["*.json"] }]
            });
            if (file?.TryGetLocalPath() is { } path && EnsureSaved(item.Id))
                _library.Export(item.Id, path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) {
            Notice = $"导出失败：{ex.Message}";
        }
    }

    public void Dispose() {
        SetGalleryVisible(false);
        _operation?.Cancel();
        _observedStorage.Saved -= OnSceneSaved;
        _desktop.ActiveSceneChanged -= Refresh;
        _desktop.PropertyChanged -= OnDesktopPropertyChanged;
    }
}
