using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Services;

namespace Desuwa.Views;

public enum DisplayTopologySelectionMode {
    Single,
    Multiple,
    SingleGroup
}

public sealed record DisplayTopologyItem(
    string PersistentId,
    int Number,
    string Name,
    int X,
    int Y,
    int Width,
    int Height,
    double Scale,
    double RefreshRateHz,
    bool IsPrimary,
    string? AssignedSceneId,
    string? AssignedSceneName,
    bool IsSelectable = true,
    string? GroupKey = null);

/// <summary>
/// Reusable visual monitor topology selector displaying each screen in its real physical
/// spatial arrangement with cached wallpaper cover previews and Fluent selection states.
/// </summary>
public sealed class DisplayTopologyView : UserControl {
    static readonly StreamGeometry CheckmarkGlyph = StreamGeometry.Parse(
        "M13.28 4.22a.75.75 0 0 1 0 1.06l-6.5 6.5a.75.75 0 0 1-1.06 0l-3-3a.75.75 0 1 1 1.06-1.06L6.25 10.19l5.97-5.97a.75.75 0 0 1 1.06 0Z");

    static readonly LinearGradientBrush TopScrimBrush = new() {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [
            new GradientStop(Color.FromArgb(196, 0, 0, 0), 0.0),
            new GradientStop(Color.FromArgb(115, 0, 0, 0), 0.65),
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
        ]
    };

    static readonly LinearGradientBrush BottomScrimBrush = new() {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0),
            new GradientStop(Color.FromArgb(128, 0, 0, 0), 0.45),
            new GradientStop(Color.FromArgb(208, 0, 0, 0), 1.0)
        ]
    };

    static readonly IBrush UnselectedScrimBrush = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
    static readonly IBrush DisabledScrimBrush = new SolidColorBrush(Color.FromArgb(132, 0, 0, 0));
    static readonly IBrush CheckUnselectedFill = new SolidColorBrush(Color.FromArgb(108, 0, 0, 0));
    static readonly IBrush CheckUnselectedBorder = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255));
    static readonly IBrush BottomBadgeFill = new SolidColorBrush(Color.FromArgb(232, 255, 255, 255));
    static readonly IBrush BottomBadgeText = new SolidColorBrush(Color.FromRgb(24, 24, 28));

    readonly TopologyPanel _panel = new();
    readonly Decorator _captureMount = new() {
        Opacity = 0,
        IsHitTestVisible = false,
        Width = 0,
        Height = 0
    };
    readonly List<Tile> _tiles = [];
    readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);

    IReadOnlyList<DisplayTopologyItem> _items = [];
    DisplayTopologySelectionMode _selectionMode = DisplayTopologySelectionMode.Multiple;
    SceneCoverService? _covers;
    Func<string, Decorator, CancellationToken, Task<Bitmap?>>? _coverLoader;
    bool _subscribed;

    public event Action? SelectionChanged;

    public DisplayTopologySelectionMode SelectionMode {
        get => _selectionMode;
        set {
            if (_selectionMode == value)
                return;
            _selectionMode = value;
            foreach (var tile in _tiles)
                tile.SetSelectionMode(value);
        }
    }

    internal SceneCoverService? Covers {
        get => _covers;
        set {
            if (ReferenceEquals(_covers, value))
                return;
            UnsubscribeCovers();
            _covers = value;
            if (IsLoaded)
                SubscribeCovers();
            ReloadAllCovers();
        }
    }

    public Func<string, Decorator, CancellationToken, Task<Bitmap?>>? CoverLoader {
        get => _coverLoader;
        set {
            if (ReferenceEquals(_coverLoader, value))
                return;
            _coverLoader = value;
            ReloadAllCovers();
        }
    }

    public IReadOnlyCollection<string> SelectedIds => _selectedIds;

    public DisplayTopologyView() {
        var tray = new Border {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = new Grid {
                Children = { _captureMount, _panel }
            }
        };
        tray.Bind(Border.BackgroundProperty, tray.GetResourceObservable("CardBackgroundFillColorSecondaryBrush"));
        tray.Bind(Border.BorderBrushProperty, tray.GetResourceObservable("CardStrokeColorDefaultBrush"));
        Content = tray;

        Loaded += (_, _) => {
            SubscribeCovers();
            ReloadAllCovers();
        };
        Unloaded += (_, _) => {
            UnsubscribeCovers();
            foreach (var tile in _tiles)
                tile.ReleaseCover();
        };
    }

    public void SetItems(IReadOnlyList<DisplayTopologyItem> items, IEnumerable<string>? initialSelectedIds = null) {
        _items = items;
        if (initialSelectedIds != null) {
            _selectedIds.Clear();
            foreach (var id in initialSelectedIds)
                _selectedIds.Add(id);
        } else {
            // Keep only still-present selections.
            var valid = new HashSet<string>(items.Select(static x => x.PersistentId), StringComparer.OrdinalIgnoreCase);
            _selectedIds.IntersectWith(valid);
        }

        if (_selectionMode == DisplayTopologySelectionMode.SingleGroup)
            ExpandGroupSelection();

        RebuildTiles();
    }

    public void SetSelectedIds(IEnumerable<string> ids, bool notify = false) {
        var next = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        if (_selectionMode == DisplayTopologySelectionMode.SingleGroup) {
            _selectedIds.Clear();
            foreach (var id in next)
                _selectedIds.Add(id);
            ExpandGroupSelection();
        } else {
            if (_selectedIds.SetEquals(next))
                return;
            _selectedIds.Clear();
            foreach (var id in next)
                _selectedIds.Add(id);
        }

        SyncTileSelectionVisuals();
        if (notify)
            SelectionChanged?.Invoke();
    }

    public void SelectAll(bool selected) {
        if (_selectionMode != DisplayTopologySelectionMode.Multiple)
            return;
        _selectedIds.Clear();
        if (selected) {
            foreach (var item in _items) {
                if (item.IsSelectable)
                    _selectedIds.Add(item.PersistentId);
            }
        }
        SyncTileSelectionVisuals();
        SelectionChanged?.Invoke();
    }

    void SubscribeCovers() {
        if (_subscribed || _covers == null)
            return;
        _covers.Invalidated += OnCoverInvalidated;
        _subscribed = true;
    }

    void UnsubscribeCovers() {
        if (!_subscribed || _covers == null)
            return;
        _covers.Invalidated -= OnCoverInvalidated;
        _subscribed = false;
    }

    Func<string, Decorator, CancellationToken, Task<Bitmap?>>? EffectiveCoverLoader() {
        if (_coverLoader != null)
            return _coverLoader;
        if (_covers is { } service)
            return async (id, mount, token) => (await service.CoverAsync(id, mount, token)).Image;
        return null;
    }

    void OnCoverInvalidated(string? sceneId) {
        if (!IsLoaded)
            return;
        var loader = EffectiveCoverLoader();
        foreach (var tile in _tiles) {
            if (sceneId == null || string.Equals(tile.Item.AssignedSceneId, sceneId, StringComparison.Ordinal))
                tile.LoadCover(loader, _captureMount);
        }
    }

    void ReloadAllCovers() {
        if (!IsLoaded)
            return;
        var loader = EffectiveCoverLoader();
        foreach (var tile in _tiles)
            tile.LoadCover(loader, _captureMount);
    }

    void RebuildTiles() {
        foreach (var tile in _tiles)
            tile.Dispose();
        _tiles.Clear();
        _panel.Children.Clear();

        var rects = new Rect[_items.Count];
        for (int i = 0; i < _items.Count; i++) {
            var item = _items[i];
            rects[i] = new Rect(item.X, item.Y, item.Width, item.Height);
            var tile = new Tile(item, _selectionMode, OnTileClicked);
            tile.SetSelected(_selectedIds.Contains(item.PersistentId));
            _tiles.Add(tile);
            _panel.Children.Add(tile);
        }

        _panel.SetPhysicalBounds(rects);
        if (IsLoaded)
            ReloadAllCovers();
    }

    void OnTileClicked(DisplayTopologyItem item) {
        if (!item.IsSelectable)
            return;

        switch (_selectionMode) {
            case DisplayTopologySelectionMode.Multiple:
                if (!_selectedIds.Remove(item.PersistentId))
                    _selectedIds.Add(item.PersistentId);
                break;

            case DisplayTopologySelectionMode.Single:
                if (_selectedIds.Count == 1 && _selectedIds.Contains(item.PersistentId))
                    return;
                _selectedIds.Clear();
                _selectedIds.Add(item.PersistentId);
                break;

            case DisplayTopologySelectionMode.SingleGroup:
                _selectedIds.Clear();
                if (!string.IsNullOrEmpty(item.GroupKey)) {
                    foreach (var candidate in _items) {
                        if (candidate.IsSelectable && string.Equals(candidate.GroupKey, item.GroupKey, StringComparison.Ordinal))
                            _selectedIds.Add(candidate.PersistentId);
                    }
                } else {
                    _selectedIds.Add(item.PersistentId);
                }
                break;
        }

        SyncTileSelectionVisuals();
        SelectionChanged?.Invoke();
    }

    void ExpandGroupSelection() {
        var activeGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in _items) {
            if (_selectedIds.Contains(item.PersistentId) && !string.IsNullOrEmpty(item.GroupKey))
                activeGroups.Add(item.GroupKey);
        }
        if (activeGroups.Count == 0)
            return;
        foreach (var item in _items) {
            if (item.IsSelectable && item.GroupKey is { } group && activeGroups.Contains(group))
                _selectedIds.Add(item.PersistentId);
        }
    }

    void SyncTileSelectionVisuals() {
        foreach (var tile in _tiles)
            tile.SetSelected(_selectedIds.Contains(tile.Item.PersistentId));
    }

    sealed class TopologyPanel : Panel {
        Rect[] _physical = [];

        internal void SetPhysicalBounds(Rect[] bounds) {
            _physical = bounds;
            InvalidateMeasure();
            InvalidateArrange();
        }

        protected override Size MeasureOverride(Size availableSize) {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 440;
            double height = double.IsFinite(availableSize.Height) ? availableSize.Height : 200;
            var rects = DisplayTopologyLayout.Arrange(_physical, new Size(width, height));
            for (int i = 0; i < Children.Count && i < rects.Length; i++)
                Children[i].Measure(rects[i].Size);
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize) {
            var rects = DisplayTopologyLayout.Arrange(_physical, finalSize);
            for (int i = 0; i < Children.Count && i < rects.Length; i++)
                Children[i].Arrange(rects[i]);
            return finalSize;
        }
    }

    sealed class Tile : Button, IDisposable {
        protected override Type StyleKeyOverride => typeof(Button);

        readonly Border _frame;
        readonly Image _coverImage;
        readonly StackPanel _emptyCenter;
        readonly Border _dimScrim;
        readonly Border _checkCircle;
        readonly PathIcon _checkIcon;
        readonly Border _bottomBar;

        CancellationTokenSource? _loadCts;
        Bitmap? _ownedBitmap;
        DisplayTopologySelectionMode _mode;
        bool _selected;

        internal DisplayTopologyItem Item { get; }

        internal Tile(DisplayTopologyItem item, DisplayTopologySelectionMode mode, Action<DisplayTopologyItem> onClick) {
            Item = item;
            _mode = mode;

            Padding = new Thickness(0);
            MinWidth = 0;
            MinHeight = 0;
            BorderThickness = new Thickness(0);
            Background = Brushes.Transparent;
            CornerRadius = new CornerRadius(8);
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            IsEnabled = item.IsSelectable;
            Cursor = item.IsSelectable ? new Cursor(StandardCursorType.Hand) : Cursor.Default;

            bool hasScene = !string.IsNullOrEmpty(item.AssignedSceneId);
            string title = $"显示器 {item.Number}";
            bool hasDistinctName = !string.IsNullOrWhiteSpace(item.Name) &&
                !string.Equals(item.Name, title, StringComparison.Ordinal);
            string topLabel = hasDistinctName
                ? $"{item.Width}×{item.Height}, {item.Name}"
                : $"{item.Width}×{item.Height}";
            string sceneLabel = hasScene ? (item.AssignedSceneName ?? "已分配壁纸") : "原生桌面";

            // Tooltip with complete monitor info.
            var refreshHz = double.IsFinite(item.RefreshRateHz) && item.RefreshRateHz > 0
                ? (int)Math.Round(item.RefreshRateHz) : 60;
            var primaryTag = item.IsPrimary ? " · 主显示器" : string.Empty;
            ToolTip.SetTip(this, $"{title}{(hasDistinctName ? $" ({item.Name})" : "")}{primaryTag}\n" +
                $"{item.Width} × {item.Height} · {refreshHz} Hz · 缩放 {item.Scale:0%}\n当前：{sceneLabel}");
            AutomationProperties.SetName(this, $"{title}，{sceneLabel}{(item.IsPrimary ? "，主显示器" : "")}");

            // Background well & cover image.
            var bgSurface = new Border();
            bgSurface.Bind(Border.BackgroundProperty, bgSurface.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));

            _coverImage = new Image {
                Stretch = Stretch.UniformToFill,
                IsVisible = false,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapInterpolationMode(_coverImage, BitmapInterpolationMode.HighQuality);

            var centerBadge = new Border {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock {
                    Text = item.Number.ToString(),
                    FontSize = 15,
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            centerBadge.Bind(Border.BackgroundProperty, centerBadge.GetResourceObservable("SubtleFillColorTertiaryBrush"));

            var emptyText = new TextBlock {
                Text = hasScene ? sceneLabel : "原生桌面",
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            emptyText.Bind(TextBlock.ForegroundProperty, emptyText.GetResourceObservable("TextFillColorSecondaryBrush"));

            _emptyCenter = new StackPanel {
                Spacing = 6,
                Margin = new Thickness(0, 18, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Children = { centerBadge, emptyText }
            };

            _dimScrim = new Border {
                IsHitTestVisible = false,
                IsVisible = false
            };

            // Top overlay bar: resolution/name + optional primary badge + optional multi-select checkmark.
            var topText = new TextBlock {
                Text = topLabel,
                FontSize = 11.5,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var primaryBadge = new Border {
                IsVisible = item.IsPrimary,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                VerticalAlignment = VerticalAlignment.Center
            };
            primaryBadge.Bind(Border.BackgroundProperty, primaryBadge.GetResourceObservable("AccentFillColorDefaultBrush"));
            var primaryText = new TextBlock {
                Text = "主",
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold
            };
            primaryText.Bind(TextBlock.ForegroundProperty, primaryText.GetResourceObservable("TextOnAccentFillColorPrimaryBrush"));
            primaryBadge.Child = primaryText;
            Grid.SetColumn(primaryBadge, 1);

            _checkIcon = new PathIcon {
                Data = CheckmarkGlyph,
                Width = 10,
                Height = 10,
                IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _checkIcon.Bind(TemplatedControl.ForegroundProperty, _checkIcon.GetResourceObservable("TextOnAccentFillColorPrimaryBrush"));

            _checkCircle = new Border {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = mode == DisplayTopologySelectionMode.Multiple && item.IsSelectable,
                Child = _checkIcon
            };
            Grid.SetColumn(_checkCircle, 2);

            var topBar = new Border {
                VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(9, 5, 8, 8),
                Background = TopScrimBrush,
                IsHitTestVisible = false,
                Child = new Grid {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                    ColumnSpacing = 6,
                    Children = { topText, primaryBadge, _checkCircle }
                }
            };

            // Bottom overlay bar (when a wallpaper is assigned): number circle + wallpaper name.
            var numBadge = new Border {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = BottomBadgeFill,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock {
                    Text = item.Number.ToString(),
                    FontSize = 10.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = BottomBadgeText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var sceneText = new TextBlock {
                Text = sceneLabel,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sceneText, 1);

            _bottomBar = new Border {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(9, 12, 9, 6),
                Background = BottomScrimBrush,
                IsVisible = hasScene,
                IsHitTestVisible = false,
                Child = new Grid {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 6,
                    Children = { numBadge, sceneText }
                }
            };

            var innerGrid = new Grid {
                Children = { bgSurface, _coverImage, _emptyCenter, _dimScrim, topBar, _bottomBar }
            };

            // Clip inner content neatly inside the rounded border.
            var clipHost = new Border {
                CornerRadius = new CornerRadius(7),
                ClipToBounds = true,
                Child = innerGrid
            };

            _frame = new Border {
                CornerRadius = new CornerRadius(8),
                Child = clipHost
            };

            Content = _frame;
            Click += (_, _) => onClick(Item);
            UpdateSelectionVisuals();
        }

        internal void SetSelectionMode(DisplayTopologySelectionMode mode) {
            _mode = mode;
            _checkCircle.IsVisible = mode == DisplayTopologySelectionMode.Multiple && Item.IsSelectable;
            UpdateSelectionVisuals();
        }

        internal void SetSelected(bool selected) {
            if (_selected == selected)
                return;
            _selected = selected;
            UpdateSelectionVisuals();
        }

        void UpdateSelectionVisuals() {
            if (!Item.IsSelectable) {
                _frame.BorderThickness = new Thickness(1);
                _frame.Bind(Border.BorderBrushProperty, _frame.GetResourceObservable("CardStrokeColorDefaultBrush"));
                _dimScrim.Background = DisabledScrimBrush;
                _dimScrim.IsVisible = true;
                _checkCircle.IsVisible = false;
                return;
            }

            if (_selected) {
                _frame.BorderThickness = new Thickness(2);
                _frame.Bind(Border.BorderBrushProperty, _frame.GetResourceObservable("AccentFillColorDefaultBrush"));
                _dimScrim.IsVisible = false;
                _checkCircle.Bind(Border.BackgroundProperty, _checkCircle.GetResourceObservable("AccentFillColorDefaultBrush"));
                _checkCircle.Bind(Border.BorderBrushProperty, _checkCircle.GetResourceObservable("AccentFillColorDefaultBrush"));
                _checkIcon.IsVisible = true;
            } else {
                _frame.BorderThickness = new Thickness(1);
                _frame.Bind(Border.BorderBrushProperty, _frame.GetResourceObservable("CardStrokeColorDefaultBrush"));
                _dimScrim.Background = UnselectedScrimBrush;
                _dimScrim.IsVisible = true;
                _checkCircle.Background = CheckUnselectedFill;
                _checkCircle.BorderBrush = CheckUnselectedBorder;
                _checkIcon.IsVisible = false;
            }
        }

        internal async void LoadCover(Func<string, Decorator, CancellationToken, Task<Bitmap?>>? loader, Decorator mount) {
            ReleaseCover();
            if (loader == null || string.IsNullOrEmpty(Item.AssignedSceneId))
                return;

            var cts = new CancellationTokenSource();
            _loadCts = cts;
            try {
                var bitmap = await loader(Item.AssignedSceneId, mount, cts.Token);
                if (cts.IsCancellationRequested) {
                    bitmap?.Dispose();
                    return;
                }
                if (bitmap == null)
                    return;
                _ownedBitmap = bitmap;
                _coverImage.Source = bitmap;
                _coverImage.IsVisible = true;
                _emptyCenter.IsVisible = false;
            } catch (OperationCanceledException) {
            } catch {
                // Keep clean centered number/name fallback if cover rendering fails.
            }
        }

        internal void ReleaseCover() {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            _coverImage.IsVisible = false;
            _coverImage.Source = null;
            _emptyCenter.IsVisible = true;
            _ownedBitmap?.Dispose();
            _ownedBitmap = null;
        }

        public void Dispose() => ReleaseCover();
    }
}
