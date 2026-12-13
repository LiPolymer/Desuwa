using System;
using System.Collections.Generic;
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

public sealed class PresetMediaItemViewModel {
    internal MediaReference Reference { get; }
    public string KindLabel { get; }
    public string FileName { get; }
    public string Path { get; }
    public string StatusLabel { get; }
    public bool IsMissing { get; }

    internal PresetMediaItemViewModel(MediaReference reference, bool isManaged, bool isMissing) {
        Reference = reference;
        Path = reference.Path;
        IsMissing = isMissing;
        KindLabel = reference.Kind switch {
            MediaKind.Image => "图片",
            MediaKind.Video => "视频",
            MediaKind.Folder => "图片文件夹",
            _ => "素材"
        };
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(reference.Path);
        var name = System.IO.Path.GetFileName(trimmed);
        FileName = string.IsNullOrWhiteSpace(name) ? reference.Path : name;
        StatusLabel = isMissing ? "已缺失" : isManaged ? "已托管" : "引用原文件";
    }
}

public sealed partial class ScenePresetItemViewModel : ViewModelBase {
    public string Id { get; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial DateTimeOffset UpdatedAt { get; set; }
    [ObservableProperty] public partial bool IsFavorite { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool CanDelete { get; set; }
    [ObservableProperty] public partial string ApplyLabel { get; set; } = "应用";
    [ObservableProperty] public partial string? MediaStatus { get; internal set; }
    [ObservableProperty] public partial bool HasMediaIssue { get; internal set; }
    [ObservableProperty] public partial bool CanRelocate { get; internal set; }
    [ObservableProperty] public partial string? MediaError { get; internal set; }
    internal MediaReference? MissingMedia { get; set; }

    public ObservableCollection<PresetMediaItemViewModel> MediaItems { get; } = [];
    public bool HasMediaItems => MediaItems.Count > 0;
    public bool HasNoMediaItems => MediaItems.Count == 0 && MediaError == null;
    public string UpdatedText => $"更新于 {UpdatedAt:yyyy-MM-dd HH:mm}";
    public string FavoriteTooltip => IsFavorite ? "取消收藏" : "收藏";

    internal GalleryPreviews Previews { get; }

    internal ScenePresetItemViewModel(ScenePresetInfo info, GalleryPreviews previews) {
        Previews = previews;
        Id = info.Id;
        Name = info.Name;
        UpdatedAt = info.UpdatedAt;
        IsFavorite = info.IsFavorite;
    }

    internal void SetMediaItems(IEnumerable<PresetMediaItemViewModel> items, string? error) {
        MediaItems.Clear();
        foreach (var item in items)
            MediaItems.Add(item);
        MediaError = error;
        OnPropertyChanged(nameof(HasMediaItems));
        OnPropertyChanged(nameof(HasNoMediaItems));
    }

    partial void OnUpdatedAtChanged(DateTimeOffset value) => OnPropertyChanged(nameof(UpdatedText));
    partial void OnIsFavoriteChanged(bool value) => OnPropertyChanged(nameof(FavoriteTooltip));
    partial void OnMediaErrorChanged(string? value) => OnPropertyChanged(nameof(HasNoMediaItems));
}

public sealed partial class GalleryViewModel : ViewModelBase, IDisposable {
    readonly DesktopService _desktop;
    readonly SceneLibrary _library;
    readonly Window _owner;
    readonly GalleryPreviews _previews;
    readonly List<ScenePresetItemViewModel> _allPresets = [];
    ScenePersistence _observedStorage;
    bool _autoCollapsedDetail;

    public ObservableCollection<ScenePresetItemViewModel> FilteredPresets { get; } = [];
    [ObservableProperty] public partial string? Notice { get; private set; }
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial int FilterIndex { get; set; }
    [ObservableProperty] public partial int SortIndex { get; set; }
    [ObservableProperty] public partial ScenePresetItemViewModel? SelectedPreset { get; set; }
    [ObservableProperty] public partial bool IsDetailOpen { get; set; } = true;
    [ObservableProperty] public partial bool IsDragOver { get; set; }

    public bool ShowDetailPane => IsDetailOpen && SelectedPreset != null;
    public bool IsEmptyFiltered => FilteredPresets.Count == 0;
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(SearchText) || FilterIndex != 0;
    public string EmptyStateText => HasActiveFilters ? "没有符合当前搜索或筛选条件的壁纸。" : "壁纸库中还没有壁纸，拖入图片或视频即可添加。";
    public string DetailToggleTooltip => IsDetailOpen ? "收起详情面板" : "展开详情面板";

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

    partial void OnSearchTextChanged(string value) {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(EmptyStateText));
        ApplyView();
    }

    partial void OnFilterIndexChanged(int value) {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(EmptyStateText));
        ApplyView();
    }

    partial void OnSortIndexChanged(int value) => ApplyView();

    partial void OnSelectedPresetChanged(ScenePresetItemViewModel? oldValue, ScenePresetItemViewModel? newValue) {
        if (oldValue != null)
            oldValue.IsSelected = false;
        if (newValue != null)
            newValue.IsSelected = true;
        OnPropertyChanged(nameof(ShowDetailPane));
    }

    partial void OnIsDetailOpenChanged(bool value) {
        OnPropertyChanged(nameof(ShowDetailPane));
        OnPropertyChanged(nameof(DetailToggleTooltip));
    }

    internal void UpdateViewportWidth(double width) {
        if (width <= 0)
            return;
        if (width < 860) {
            if (IsDetailOpen) {
                _autoCollapsedDetail = true;
                IsDetailOpen = false;
            }
        } else if (_autoCollapsedDetail) {
            _autoCollapsedDetail = false;
            IsDetailOpen = true;
        }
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
        var existingById = _allPresets.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var previousSelectedId = SelectedPreset?.Id;
        _allPresets.Clear();
        bool canDelete = _library.Presets.Count > 1;
        foreach (var preset in _library.Presets) {
            if (existingById.TryGetValue(preset.Id, out var item)) {
                item.Name = preset.Name;
                item.UpdatedAt = preset.UpdatedAt;
                item.IsFavorite = preset.IsFavorite;
                item.IsActive = preset.Id == _desktop.ActiveSceneId;
                item.CanDelete = canDelete;
            } else {
                item = new ScenePresetItemViewModel(preset, _previews) {
                    IsActive = preset.Id == _desktop.ActiveSceneId,
                    CanDelete = canDelete
                };
            }
            UpdateItemLabel(item);
            _allPresets.Add(item);
        }

        ApplyView();
        var nextSelected = (previousSelectedId != null ? _allPresets.FirstOrDefault(p => p.Id == previousSelectedId) : null)
            ?? _allPresets.FirstOrDefault(p => p.IsActive)
            ?? FilteredPresets.FirstOrDefault()
            ?? _allPresets.FirstOrDefault();
        SelectedPreset = nextSelected;
        RefreshMedia();
    }

    void ApplyView() {
        var query = SearchText.Trim();
        IEnumerable<ScenePresetItemViewModel> queryable = _allPresets;

        if (FilterIndex == 1)
            queryable = queryable.Where(p => p.IsFavorite);
        else if (FilterIndex == 2)
            queryable = queryable.Where(p => p.HasMediaIssue);

        if (query.Length > 0) {
            queryable = queryable.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.MediaItems.Any(m => m.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                      m.Path.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        queryable = SortIndex switch {
            1 => queryable.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(p => p.UpdatedAt),
            _ => queryable.OrderByDescending(p => p.UpdatedAt).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
        };

        var result = queryable.ToList();
        SyncCollection(FilteredPresets, result);
        OnPropertyChanged(nameof(IsEmptyFiltered));
    }

    static void SyncCollection(ObservableCollection<ScenePresetItemViewModel> target, List<ScenePresetItemViewModel> desired) {
        if (target.Count == desired.Count) {
            bool same = true;
            for (int i = 0; i < desired.Count; i++) {
                if (!ReferenceEquals(target[i], desired[i])) {
                    same = false;
                    break;
                }
            }
            if (same)
                return;
        }
        target.Clear();
        foreach (var item in desired)
            target.Add(item);
    }

    void RefreshActionLabels() {
        foreach (var item in _allPresets)
            UpdateItemLabel(item);
    }

    void UpdateItemLabel(ScenePresetItemViewModel item) {
        item.ApplyLabel = item.IsActive && _desktop.IsEnabled
            ? (_desktop.CanEdit ? "编辑壁纸" : "使用中")
            : "应用";
    }

    [RelayCommand]
    void SelectPreset(ScenePresetItemViewModel item) => SelectedPreset = item;

    [RelayCommand]
    void OpenDetail(ScenePresetItemViewModel item) {
        SelectedPreset = item;
        _autoCollapsedDetail = false;
        IsDetailOpen = true;
    }

    [RelayCommand]
    void ToggleDetail() {
        _autoCollapsedDetail = false;
        IsDetailOpen = !IsDetailOpen;
    }

    [RelayCommand]
    void ClearFilters() {
        SearchText = string.Empty;
        FilterIndex = 0;
    }

    [RelayCommand]
    void ToggleFavorite(ScenePresetItemViewModel item) {
        Notice = null;
        try {
            var next = !item.IsFavorite;
            _library.SetFavorite(item.Id, next);
            item.IsFavorite = next;
            if (FilterIndex == 1)
                ApplyView();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"更新收藏失败：{ex.Message}";
        }
    }

    [RelayCommand]
    void CreateTemplate(SceneTemplate template) {
        Notice = null;
        try {
            var created = _library.CreateFromTemplate(template);
            Refresh();
            SelectedPreset = _allPresets.FirstOrDefault(p => p.Id == created.Id) ?? SelectedPreset;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"创建壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task ApplyOrEditAsync(ScenePresetItemViewModel item) {
        Notice = null;
        SelectedPreset = item;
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
            var copy = _library.Duplicate(item.Id);
            Refresh();
            SelectedPreset = _allPresets.FirstOrDefault(p => p.Id == copy.Id) ?? SelectedPreset;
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
