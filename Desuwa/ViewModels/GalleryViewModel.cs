using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;
using Icon = FluentIcons.Common.Icon;

namespace Desuwa.ViewModels;

public sealed class PresetMediaItemViewModel {
    internal MediaReference Reference { get; }
    public string KindLabel { get; }
    public string FileName { get; }
    public string Path { get; }
    public string StatusLabel { get; }
    public bool IsMissing { get; }

    internal PresetMediaItemViewModel(MediaReference reference, IFileResolver resolver) {
        Reference = reference;
        FileName = resolver.DisplayName(reference.Source);
        Path = reference.Path.Length == 0 ? FileName : reference.Path;
        IsMissing = reference.Missing;
        KindLabel = reference.Type.Name;
        StatusLabel = IsMissing ? "已缺失"
            : reference.Source is FileReference.Managed managed
                ? (resolver is ScopedAssetServices scoped && scoped.Bundle?.Assets.Find(managed.AssetId) != null ? "包内素材" : "已托管")
                : "引用原文件";
    }
}

public sealed partial class ScenePresetItemViewModel : ViewModelBase {
    public string Id { get; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial DateTimeOffset UpdatedAt { get; set; }
    [ObservableProperty] public partial bool IsFavorite { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial string ActiveBadgeText { get; set; } = "使用中";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAssignedDisplaysText))]
    public partial string? AssignedDisplaysText { get; set; }
    [ObservableProperty] public partial bool CanApplyToOtherDisplays { get; set; }
    [ObservableProperty] public partial bool CanApplyOrEdit { get; set; } = true;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool CanDelete { get; set; }
    [ObservableProperty] public partial string ApplyLabel { get; set; } = "应用";
    [ObservableProperty] public partial Icon ApplyIcon { get; private set; } = Icon.DesktopArrowRight;
    [ObservableProperty] public partial bool ShowDisplayAction { get; private set; }
    [ObservableProperty] public partial string? MediaStatus { get; internal set; }
    [ObservableProperty] public partial bool HasMediaIssue { get; internal set; }
    [ObservableProperty] public partial bool CanRelocate { get; internal set; }
    [ObservableProperty] public partial string? MediaError { get; internal set; }
    internal MediaReference? MissingMedia { get; set; }

    public ObservableCollection<PresetMediaItemViewModel> MediaItems { get; } = [];
    public bool HasMediaItems => MediaItems.Count > 0;
    public bool HasNoMediaItems => MediaStatus != null && MediaItems.Count == 0 && MediaError == null;
    public bool HasAssignedDisplaysText => !string.IsNullOrWhiteSpace(AssignedDisplaysText);
    public string UpdatedText => $"更新于 {UpdatedAt:yyyy-MM-dd HH:mm}";
    public string FavoriteTooltip => IsFavorite ? "取消收藏" : "收藏";

    internal GalleryViewModel Gallery { get; }
    internal GalleryMetadata? Metadata { get; set; }
    internal Task<bool>? MediaCheck { get; set; }
    internal int MediaScan { get; set; }
    internal int MediaRevision { get; set; }
    internal bool Removed { get; set; }

    internal ScenePresetItemViewModel(ScenePresetInfo info, GalleryViewModel gallery) {
        Gallery = gallery;
        Id = info.Id;
        Name = info.Name;
        UpdatedAt = info.UpdatedAt;
        IsFavorite = info.IsFavorite;
    }

    internal void UpdateActions(bool isRunning, bool canEdit, bool hasOtherDisplays) {
        CanApplyToOtherDisplays = isRunning && hasOtherDisplays;
        CanApplyOrEdit = !isRunning || canEdit || hasOtherDisplays;
        ShowDisplayAction = CanApplyToOtherDisplays && canEdit;
        (ApplyLabel, ApplyIcon) = !isRunning ? ("应用", Icon.DesktopArrowRight)
            : canEdit ? ("编辑壁纸", Icon.Edit)
            : hasOtherDisplays ? ("应用到其他显示器…", Icon.Desktop)
            : ("使用中", Icon.DesktopCheckmark);
    }

    internal void SetMediaItems(GalleryMetadata? metadata, string? error) {
        if (ReferenceEquals(Metadata, metadata) && MediaError == error)
            return;
        Metadata = metadata;
        var items = metadata?.Items ?? [];
        var missing = items.FirstOrDefault(d => d.IsMissing);
        MissingMedia = missing?.Reference;
        CanRelocate = missing != null;
        HasMediaIssue = CanRelocate || error != null;
        MediaStatus = error ?? (missing != null ? $"缺少素材：{missing.FileName}"
            : items.Length switch {
                0 => "纯场景（无外部素材）",
                1 => items[0].StatusLabel,
                _ => $"{items.Length} 项素材"
            });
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
    readonly PrefabLibrary _prefabs;
    readonly Window _owner;
    internal SceneCoverService Covers { get; }
    readonly WallpaperPackageService _packages;
    readonly IExperienceSettings? _experience;
    readonly List<ScenePresetItemViewModel> _allPresets = [];
    bool _autoCollapsedDetail;
    CancellationTokenSource? _summaryRequest;

    internal event Action? LibraryChanged;

    public ObservableCollection<ScenePresetItemViewModel> FilteredPresets { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DesktopNotice)), NotifyPropertyChangedFor(nameof(HasDesktopAlerts))]
    public partial string? Notice { get; private set; }
    [ObservableProperty] public partial bool IsNoticeError { get; private set; } = true;
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial int FilterIndex { get; set; }
    [ObservableProperty] public partial int SortIndex { get; set; }
    [ObservableProperty] public partial ScenePresetItemViewModel? SelectedPreset { get; set; }
    [ObservableProperty] public partial bool IsDetailOpen { get; set; } = true;
    [ObservableProperty] public partial bool IsDragOver { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowSceneSummary))]
    public partial SceneSummary? SelectedSceneSummary { get; private set; }

    public bool IsPowerMode => _experience?.PowerMode == true;
    public bool ShowSceneSummary => IsPowerMode && SelectedSceneSummary != null;
    public bool ShowDetailPane => IsDetailOpen && SelectedPreset != null;
    public bool IsEmptyFiltered => FilteredPresets.Count == 0;
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(SearchText) || FilterIndex != 0;
    public string EmptyStateText => HasActiveFilters ? "没有符合当前搜索或筛选条件的壁纸。" : "壁纸库中还没有壁纸，拖入图片或视频即可添加。";
    public string DetailToggleTooltip => IsDetailOpen ? "收起详情面板" : "展开详情面板";

    internal GalleryViewModel(DesktopService desktop, SceneLibrary library, Window owner, AssetServices assets, SceneCoverService covers, IExperienceSettings? experience = null) {
        _assets = assets.Library;
        _prefabs = assets.Prefabs;
        _media = new WallpaperMedia(library.Registry, _assets);
        _desktop = desktop;
        _library = library;
        _owner = owner;
        Covers = covers;
        _packages = new WallpaperPackageService(library, _assets, assets.Prefabs);
        _experience = experience;
        Notice = library.RecoveryNotice;
        IsNoticeError = library.RecoveryNotice != null;
        _desktop.SceneSaved += OnSceneSaved;
        _library.MetadataChanged += OnMetadataChanged;
        _desktop.ActiveSceneChanged += Refresh;
        _desktop.PropertyChanged += OnDesktopPropertyChanged;
        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;
        InitParameters(assets);
        Refresh();
    }

    void OnExperienceChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is not (null or "" or nameof(IExperienceSettings.PowerMode)))
            return;
        OnPropertyChanged(nameof(IsPowerMode));
        RefreshSelectedSceneSummary();
    }

    void RefreshSelectedSceneSummary() {
        _summaryRequest?.Cancel();
        SelectedSceneSummary = null;
        if (!_visible || !IsDetailOpen || !IsPowerMode || SelectedPreset is not { } preset) return;
        _ = LoadSummaryAsync(preset.Id);
    }

    async Task LoadSummaryAsync(string id) {
        using var request = new CancellationTokenSource();
        _summaryRequest = request;
        try {
            var summary = await SceneSummary.TryReadFileAsync(_library.GetScenePath(id), request.Token);
            if (!request.IsCancellationRequested)
                SelectedSceneSummary = summary;
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } catch (KeyNotFoundException) {
            // The selected preset was removed during a library refresh.
        } finally {
            if (_summaryRequest == request) _summaryRequest = null;
        }
    }

    [RelayCommand]
    void OpenSelectedSceneFolder() {
        if (SelectedSceneSummary is { } summary)
            ShellLauncher.RevealInExplorer(summary.FilePath);
    }

    internal ScopedAssetServices CreateScopedServices(string sceneId) =>
        new(_library.Bundles.GetBundle(sceneId), _assets, _prefabs);

    void SetSuccessNotice(string message) {
        IsNoticeError = false;
        Notice = message;
    }

    internal void ReportDropError(string message) {
        IsNoticeError = true;
        Notice = message;
    }

    partial void OnNoticeChanged(string? value) {
        if (value == null)
            IsNoticeError = true;
    }

    partial void OnSearchTextChanged(string value) => UpdateFilter();
    partial void OnFilterIndexChanged(int value) => UpdateFilter();

    void UpdateFilter() {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(EmptyStateText));
        ApplyView();
        IndexMedia();
    }

    partial void OnSortIndexChanged(int value) => ApplyView();

    partial void OnSelectedPresetChanged(ScenePresetItemViewModel? oldValue, ScenePresetItemViewModel? newValue) {
        if (oldValue != null)
            oldValue.IsSelected = false;
        if (newValue != null) {
            newValue.IsSelected = true;
            _ = CheckMediaAsync(newValue);
            _ = LoadExposedParametersAsync(newValue);
        }
        RefreshSelectedSceneSummary();
        OnPropertyChanged(nameof(ShowDetailPane));
    }

    partial void OnIsDetailOpenChanged(bool value) {
        RefreshSelectedSceneSummary();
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

    void OnMetadataChanged(ScenePresetInfo preset) {
        if (_allPresets.FirstOrDefault(p => p.Id == preset.Id) is not { } item) return;
        item.Name = preset.Name;
        item.UpdatedAt = preset.UpdatedAt;
        ApplyView();
        NotifyLibraryChanged();
    }

    void OnSceneSaved(string sceneId) {
        if (_allPresets.FirstOrDefault(p => p.Id == sceneId) is { } item) {
            InvalidateMedia(item);
            if (ReferenceEquals(SelectedPreset, item)) {
                _ = LoadExposedParametersAsync(item);
                RefreshSelectedSceneSummary();
            }
        }
    }

    void OnDesktopPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(DesktopService.IsEnabled) or nameof(DesktopService.CanEdit) or nameof(DesktopService.Displays)) {
            RefreshActionLabels();
            if (e.PropertyName == nameof(DesktopService.IsEnabled))
                OnPropertyChanged(nameof(ToggleDesktopTooltip));
        } else if (e.PropertyName == nameof(DesktopService.SaveFailures)) {
            SyncSaveFailures();
        } else if (e.PropertyName == nameof(DesktopService.Notice)) {
            OnPropertyChanged(nameof(DesktopNotice));
            OnPropertyChanged(nameof(HasDesktopAlerts));
        } else if (e.PropertyName == nameof(DesktopService.SceneNotices)) {
            OnPropertyChanged(nameof(HasSceneNotices));
            OnPropertyChanged(nameof(HasDesktopAlerts));
        } else if (e.PropertyName == nameof(DesktopService.IsPanicHotKeyRegistered)) {
            OnPropertyChanged(nameof(ToggleDesktopTooltip));
        }
    }

    void Refresh() {
        StopObservingMedia();
        var existingById = _allPresets.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var previousSelectedId = SelectedPreset?.Id;
        _allPresets.Clear();
        bool canDelete = _library.Presets.Count > 1;
        foreach (var preset in _library.Presets) {
            if (existingById.Remove(preset.Id, out var item)) {
                item.Name = preset.Name;
                item.UpdatedAt = preset.UpdatedAt;
                item.IsFavorite = preset.IsFavorite;
                item.CanDelete = canDelete;
            } else {
                item = new ScenePresetItemViewModel(preset, this) {
                    CanDelete = canDelete
                };
            }
            UpdateItemState(item);
            _allPresets.Add(item);
        }
        foreach (var removed in existingById.Values)
            removed.Removed = true;

        ApplyView();
        var nextSelected = (previousSelectedId != null ? _allPresets.FirstOrDefault(p => p.Id == previousSelectedId) : null)
            ?? _allPresets.FirstOrDefault(p => p.IsActive)
            ?? FilteredPresets.FirstOrDefault()
            ?? _allPresets.FirstOrDefault();
        SelectedPreset = nextSelected;
        SyncSaveFailures();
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
            UpdateItemState(item);
    }

    void UpdateItemState(ScenePresetItemViewModel item) {
        var displays = _desktop.Displays;
        int totalDisplays = displays.Count;
        var assignedDisplays = _desktop.GetDisplaysForScene(item.Id);
        bool isRunning = _desktop.IsSceneRunning(item.Id);
        bool canEdit = _desktop.CanEditScene(item.Id);
        bool isAssigned = assignedDisplays.Count > 0 ||
            (totalDisplays == 0 && string.Equals(item.Id, _desktop.ActiveSceneId, StringComparison.Ordinal));

        item.IsActive = isAssigned;
        item.ActiveBadgeText = totalDisplays >= 2 && assignedDisplays.Count > 0 && assignedDisplays.Count < totalDisplays
            ? $"使用中 · {assignedDisplays.Count}/{totalDisplays}"
            : "使用中";
        item.AssignedDisplaysText = assignedDisplays.Count > 0
            ? $"已分配：{string.Join("、", assignedDisplays.Select(static d => $"显示器 {d.Number}"))}"
            : null;

        bool hasOtherDisplays = totalDisplays >= 2 && assignedDisplays.Count < totalDisplays;
        item.UpdateActions(isRunning, canEdit, hasOtherDisplays);
    }

    string GetPresetName(string sceneId) =>
        _library.Presets.FirstOrDefault(p => string.Equals(p.Id, sceneId, StringComparison.Ordinal))?.Name ?? sceneId;

    void NotifyLibraryChanged() => LibraryChanged?.Invoke();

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

    internal string CreateFromLesson(string title, Framework.Runtime.SceneSurface surface) {
        var created = _library.Add(title, surface.Document);
        Refresh();
        NotifyLibraryChanged();
        try {
            _library.Covers.Seed(created.Id, SceneCoverService.Capture(surface));
        } catch (Exception ex) when (SceneCoverService.ImageError(ex)) {
            // An asynchronous preview may not have a frame yet. Desktop playback will supply it.
        }
        return created.Name;
    }

    [RelayCommand]
    void CreateTemplate(SceneTemplate template) {
        Notice = null;
        try {
            var created = _library.CreateFromTemplate(template);
            Refresh();
            NotifyLibraryChanged();
            SelectedPreset = _allPresets.FirstOrDefault(p => p.Id == created.Id) ?? SelectedPreset;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"创建壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task ApplyOrEditAsync(ScenePresetItemViewModel item) {
        Notice = null;
        SelectedPreset = item;
        if (_desktop.IsSceneRunning(item.Id)) {
            if (_desktop.CanEditScene(item.Id)) {
                _desktop.EditScene(item.Id);
                return;
            }
            if (!item.CanApplyToOtherDisplays)
                return;
        }
        await ApplyToDisplaysAsync(item);
    }

    [RelayCommand]
    async Task ApplyToDisplaysAsync(ScenePresetItemViewModel item) {
        Notice = null;
        SelectedPreset = item;
        var targets = await PickTargetDisplaysAsync(item.Id, item.Name);
        if (targets == null)
            return;
        await RunMediaOperation("正在检查素材…", token => ApplyToTargetsAsync(item.Id, targets, validated: false, enable: true, token));
    }

    async Task<string[]?> PickTargetDisplaysAsync(string sceneId, string sceneName) {
        var displays = _desktop.Displays;
        if (displays.Count == 0)
            return [];
        if (displays.Count == 1)
            return [displays[0].PersistentId];

        bool isRunning = _desktop.IsSceneRunning(sceneId);
        bool anyAssigned = displays.Any(d => string.Equals(d.AssignedSceneId, sceneId, StringComparison.Ordinal));
        bool allAssigned = displays.All(d => string.Equals(d.AssignedSceneId, sceneId, StringComparison.Ordinal));

        var topologyItems = new List<DisplayTopologyItem>(displays.Count);
        var initialSelected = new List<string>(displays.Count);
        foreach (var display in displays) {
            bool assignedHere = string.Equals(display.AssignedSceneId, sceneId, StringComparison.Ordinal);
            bool defaultChecked = isRunning && anyAssigned && !allAssigned ? !assignedHere
                : anyAssigned && !allAssigned ? assignedHere
                : true;
            if (defaultChecked)
                initialSelected.Add(display.PersistentId);

            topologyItems.Add(new DisplayTopologyItem(
                PersistentId: display.PersistentId,
                Number: display.Number,
                Name: display.Name,
                X: display.X,
                Y: display.Y,
                Width: display.Width,
                Height: display.Height,
                Scale: display.Scale,
                RefreshRateHz: display.RefreshRateHz,
                IsPrimary: display.IsPrimary,
                AssignedSceneId: display.AssignedSceneId,
                AssignedSceneName: display.AssignedSceneId is { } curId ? GetPresetName(curId) : null,
                IsSelectable: true));
        }

        double topologyHeight = ComputeTopologyHeight(topologyItems);
        var topology = new DisplayTopologyView {
            SelectionMode = DisplayTopologySelectionMode.Multiple,
            Covers = Covers,
            Preview = new(sceneId, sceneName, "待应用", "已应用"),
            Height = topologyHeight
        };
        topology.SetItems(topologyItems, initialSelected);
        var dialog = BuildTargetDialog(topology, topologyItems, sceneName, _owner.Bounds.Width, _desktop.IdentifyDisplays);
        if (await dialog.ShowAsync(_owner) != FAContentDialogResult.Primary)
            return null;
        return displays.Where(d => topology.SelectedIds.Contains(d.PersistentId))
            .Select(static d => d.PersistentId).ToArray();
    }

    static FAContentDialog BuildTargetDialog(DisplayTopologyView topology, IReadOnlyList<DisplayTopologyItem> displays,
        string sceneName, double ownerWidth, Action identifyDisplays) {
        var dialog = new FAContentDialog {
            Title = "应用壁纸",
            PrimaryButtonText = "应用",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        };

        var selectAll = new CheckBox {
            Content = "全选",
            IsThreeState = false,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var identify = new Button {
            Content = new StackPanel {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = {
                    new FluentIcons.Avalonia.Fluent.FluentIcon { Icon = Icon.Desktop, FontSize = 16, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "识别显示器" }
                }
            },
            Padding = new Thickness(10, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        identify.Click += (_, _) => identifyDisplays();

        var summary = new TextBlock {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        summary.Bind(TextBlock.ForegroundProperty, summary.GetResourceObservable("TextFillColorSecondaryBrush"));

        void SyncSelectionState() {
            int count = topology.SelectedIds.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            selectAll.IsChecked = count == displays.Count ? true : count == 0 ? false : null;
            summary.Text = count == 0
                ? "请至少选择一台显示器"
                : count == displays.Count
                    ? $"将应用至全部 {count} 台显示器"
                    : $"将应用至显示器 {string.Join("、", displays.Where(d => topology.SelectedIds.Contains(d.PersistentId)).Select(static d => d.Number))}";
        }

        topology.SelectionChanged += SyncSelectionState;
        // A partial selection should expand to all, regardless of the checkbox's null → false cycle.
        selectAll.Click += (_, _) => topology.SelectAll(topology.SelectedIds.Count != displays.Count);
        SyncSelectionState();

        var actions = new StackPanel {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { selectAll, identify }
        };
        Grid.SetColumn(actions, 1);

        var header = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            Children = {
                new TextBlock {
                    Text = $"选择要应用「{sceneName}」的显示器",
                    TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                },
                actions
            }
        };

        dialog.Content = new StackPanel {
            MinWidth = Math.Clamp(ownerWidth - 112, 300, 460),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 10,
            Children = { header, topology, summary }
        };

        return dialog;
    }

    static double ComputeTopologyHeight(IReadOnlyList<DisplayTopologyItem> items) {
        if (items.Count <= 1)
            return 216;
        double minX = items.Min(static d => (double)d.X);
        double minY = items.Min(static d => (double)d.Y);
        double maxX = items.Max(static d => (double)d.X + Math.Max(1, d.Width));
        double maxY = items.Max(static d => (double)d.Y + Math.Max(1, d.Height));
        double aspect = (maxY - minY) / Math.Max(1, maxX - minX);
        return aspect > 0.75 ? 272 : 224;
    }

    bool EnsureSaved(string id) {
        if (_desktop.FlushScene(id, out var failure))
            return true;
        Notice = failure ?? "保存场景失败，请重试。";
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
            NotifyLibraryChanged();
            SelectedPreset = _allPresets.FirstOrDefault(p => p.Id == copy.Id) ?? SelectedPreset;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Notice = $"复制壁纸失败：{ex.Message}";
        }
    }

    [RelayCommand]
    async Task RenamePresetAsync(ScenePresetItemViewModel item) {
        Notice = null;
        var input = new TextBox { Text = item.Name, PlaceholderText = "输入壁纸名称", MaxLength = 128 };
        var dialog = new FAContentDialog {
            Title = "重命名壁纸",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text)
        };
        input.TextChanging += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        input.AttachedToVisualTree += (_, _) => {
            input.Focus();
            input.SelectAll();
        };
        var result = await dialog.ShowAsync(_owner);
        if (result != FAContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text))
            return;
        try {
            _library.Rename(item.Id, input.Text);
            Refresh();
            NotifyLibraryChanged();
        } catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) {
            IsNoticeError = true;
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
            Content = $"确定要删除「{item.Name}」吗？此操作无法撤销。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(_owner);
        if (result != FAContentDialogResult.Primary)
            return;

        var fallback = _library.Presets.FirstOrDefault(p => p.Id != item.Id);
        if (fallback == null)
            return;

        await RunMediaOperation("正在删除壁纸…", async token => {
            if (_desktop.IsSceneAssigned(item.Id))
                await ValidateMediaAsync(fallback.Id, token);
            token.ThrowIfCancellationRequested();
            if (!_desktop.DeleteScene(item.Id, fallback.Id)) {
                Notice = _desktop.Notice ?? "未能切换壁纸，已取消删除。";
                return;
            }
            Refresh();
            NotifyLibraryChanged();
        });
    }

    [RelayCommand]
    async Task ExportPresetAsync(ScenePresetItemViewModel item) {
        Notice = null;
        string? path;
        try {
            var invalid = Path.GetInvalidFileNameChars();
            var safeName = string.Concat(item.Name.Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd(' ', '.');
            if (safeName.Length == 0)
                safeName = "wallpaper";
            using var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = "导出壁纸",
                SuggestedFileName = $"{safeName}.desu.zip",
                DefaultExtension = "desu.zip",
                FileTypeChoices = [
                    new FilePickerFileType("Desuwa 壁纸包") { Patterns = ["*.desu.zip"] },
                    new FilePickerFileType("Desuwa 场景 JSON") { Patterns = ["*.json"] }
                ]
            });
            path = file?.TryGetLocalPath();
            if (path == null)
                return;
            if (!WallpaperPackage.IsPackagePath(path)) {
                if (EnsureSaved(item.Id)) {
                    _library.Export(item.Id, path);
                    SetSuccessNotice($"已导出场景：{Path.GetFileName(path)}");
                }
                return;
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) {
            IsNoticeError = true;
            Notice = $"导出失败：{ex.Message}";
            return;
        }
        await ExportPackageAsync(item, path);
    }

    public void Dispose() {
        SetGalleryVisible(false);
        _operation?.Cancel();
        DisposeParameters();
        _desktop.SceneSaved -= OnSceneSaved;
        _library.MetadataChanged -= OnMetadataChanged;
        _desktop.ActiveSceneChanged -= Refresh;
        _desktop.PropertyChanged -= OnDesktopPropertyChanged;
        if (_experience != null)
            _experience.PropertyChanged -= OnExperienceChanged;
    }
}
