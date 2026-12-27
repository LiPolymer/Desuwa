using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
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

    // Labels are over arbitrary wallpaper pixels, not a theme surface.
    static readonly IBrush Glass = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    static readonly LinearGradientBrush BottomScrimBrush = new() {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
            new GradientStop(Color.FromArgb(166, 0, 0, 0), 0.55),
            new GradientStop(Color.FromArgb(210, 0, 0, 0), 1)
        ]
    };

    internal sealed record SelectionPreview(string SceneId, string Name, string SelectedLabel, string MatchingLabel);
    internal SelectionPreview? Preview { get; init; }

    // One bitmap per distinct scene, shared by mirrored screens and both preview states.
    readonly Dictionary<string, Cover> _images = new(StringComparer.Ordinal);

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
            NormalizeSelection(_selectedIds.ToArray());
            foreach (var tile in _tiles) {
                tile.SetSelectionMode(value);
                tile.SetSelected(_selectedIds.Contains(tile.Item.PersistentId));
            }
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
            Padding = new Thickness(8),
            Child = new Grid {
                Children = { _captureMount, _panel }
            }
        };
        tray.Bind(Border.BackgroundProperty, tray.GetResourceObservable("SubtleFillColorSecondaryBrush"));
        Content = tray;

        Loaded += (_, _) => {
            SubscribeCovers();
            ReloadAllCovers();
        };
        Unloaded += (_, _) => {
            UnsubscribeCovers();
            foreach (var tile in _tiles)
                tile.SetImages(null, null);
            foreach (var image in _images.Values)
                image.Dispose();
            _images.Clear();
        };
    }

    public void SetItems(IReadOnlyList<DisplayTopologyItem> items, IEnumerable<string>? initialSelectedIds = null) {
        _items = items;
        NormalizeSelection(initialSelectedIds ?? _selectedIds.ToArray());
        SyncTiles();
    }

    public void SetSelectedIds(IEnumerable<string> ids, bool notify = false) {
        var previous = new HashSet<string>(_selectedIds, StringComparer.OrdinalIgnoreCase);
        NormalizeSelection(ids);
        if (_selectedIds.SetEquals(previous))
            return;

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

    void NormalizeSelection(IEnumerable<string> candidates) {
        _selectedIds.Clear();
        var selectableById = new Dictionary<string, DisplayTopologyItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _items) {
            if (item.IsSelectable)
                selectableById[item.PersistentId] = item;
        }

        switch (_selectionMode) {
            case DisplayTopologySelectionMode.Multiple:
                foreach (var id in candidates) {
                    if (selectableById.ContainsKey(id))
                        _selectedIds.Add(id);
                }
                break;

            case DisplayTopologySelectionMode.Single:
                foreach (var id in candidates) {
                    if (selectableById.ContainsKey(id)) {
                        _selectedIds.Add(id);
                        break;
                    }
                }
                break;

            case DisplayTopologySelectionMode.SingleGroup:
                DisplayTopologyItem? anchor = null;
                foreach (var id in candidates) {
                    if (selectableById.TryGetValue(id, out anchor))
                        break;
                }
                if (anchor != null) {
                    if (!string.IsNullOrEmpty(anchor.GroupKey)) {
                        foreach (var item in _items) {
                            if (item.IsSelectable && string.Equals(item.GroupKey, anchor.GroupKey, StringComparison.Ordinal))
                                _selectedIds.Add(item.PersistentId);
                        }
                    } else {
                        _selectedIds.Add(anchor.PersistentId);
                    }
                }
                break;
        }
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
        if (!Dispatcher.UIThread.CheckAccess()) {
            Dispatcher.UIThread.Post(() => OnCoverInvalidated(sceneId));
            return;
        }
        if (!IsLoaded) return;
        if (sceneId == null) ReloadAllCovers();
        else if (_images.TryGetValue(sceneId, out var image))
            LoadCover(sceneId, image, EffectiveCoverLoader());
    }

    void ReloadAllCovers() {
        if (IsLoaded) SyncCovers(reload: true);
    }

    void SyncCovers(bool reload) {
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        if (Preview != null) wanted.Add(Preview.SceneId);
        foreach (var tile in _tiles)
            if (tile.Item.AssignedSceneId is { Length: > 0 } id) wanted.Add(id);

        var loader = EffectiveCoverLoader();
        foreach (var id in wanted) {
            if (!_images.TryGetValue(id, out var image))
                _images.Add(id, image = new Cover());
            else if (!reload) continue;
            LoadCover(id, image, loader);
        }
        RefreshImages();
        foreach (var (id, image) in _images) {
            if (wanted.Contains(id)) continue;
            _images.Remove(id);
            image.Dispose();
        }
    }

    void RefreshImages() {
        var target = Preview == null ? null : _images.GetValueOrDefault(Preview.SceneId)?.Bitmap;
        foreach (var tile in _tiles) {
            var current = tile.Item.AssignedSceneId is { } id ? _images.GetValueOrDefault(id)?.Bitmap : null;
            tile.SetImages(current, target);
        }
    }

    sealed class Cover : IDisposable {
        internal CancellationTokenSource? Request;
        internal Bitmap? Bitmap;

        public void Dispose() {
            Request?.Cancel();
            Bitmap?.Dispose();
        }
    }

    async void LoadCover(string id, Cover image, Func<string, Decorator, CancellationToken, Task<Bitmap?>>? loader) {
        image.Request?.Cancel();
        using var request = image.Request = new CancellationTokenSource();
        Bitmap? next = null;
        try {
            if (loader != null)
                next = await loader(id, _captureMount, request.Token);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
            return;
        } catch (Exception ex) when (SceneCoverService.PreviewError(ex)) {
            // A missing or unreadable cover must not prevent selecting the monitor.
        } finally {
            if (image.Request == request) image.Request = null;
        }
        if (request.IsCancellationRequested) {
            next?.Dispose();
            return;
        }
        var previous = image.Bitmap;
        image.Bitmap = next;
        RefreshImages();
        previous?.Dispose();
    }

    void SyncTiles() {
        var existingById = new Dictionary<string, Tile>(_tiles.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var tile in _tiles)
            existingById[tile.Item.PersistentId] = tile;

        var nextTiles = new List<Tile>(_items.Count);
        var rects = new Rect[_items.Count];

        for (int i = 0; i < _items.Count; i++) {
            var item = _items[i];
            rects[i] = new Rect(item.X, item.Y, item.Width, item.Height);
            if (!existingById.Remove(item.PersistentId, out var tile))
                tile = new Tile(Preview, OnTileClicked);
            tile.Update(item, _selectionMode, _selectedIds.Contains(item.PersistentId));
            nextTiles.Add(tile);
        }

        foreach (var obsolete in existingById.Values)
            obsolete.SetImages(null, null);

        bool orderChanged = _tiles.Count != nextTiles.Count;
        if (!orderChanged) {
            for (int i = 0; i < nextTiles.Count; i++) {
                if (!ReferenceEquals(_tiles[i], nextTiles[i])) {
                    orderChanged = true;
                    break;
                }
            }
        }

        _tiles.Clear();
        _tiles.AddRange(nextTiles);

        if (orderChanged) {
            _panel.Children.Clear();
            foreach (var tile in _tiles)
                _panel.Children.Add(tile);
        }

        _panel.SetPhysicalBounds(rects);
        if (IsLoaded) SyncCovers(reload: false);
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
                NormalizeSelection([item.PersistentId]);
                break;
        }

        SyncTileSelectionVisuals();
        SelectionChanged?.Invoke();
    }

    void SyncTileSelectionVisuals() {
        foreach (var tile in _tiles)
            tile.SetSelected(_selectedIds.Contains(tile.Item.PersistentId));
    }

    sealed class TopologyPanel : Panel {
        Rect[] _physical = [];

        internal void SetPhysicalBounds(Rect[] bounds) {
            if (_physical.Length == bounds.Length) {
                bool same = true;
                for (int i = 0; i < bounds.Length; i++) {
                    if (_physical[i] != bounds[i]) {
                        same = false;
                        break;
                    }
                }
                if (same)
                    return;
            }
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

    sealed class Tile : Button {
        protected override Type StyleKeyOverride => typeof(Button);
        readonly SelectionPreview? _preview;
        readonly Image _current = CoverImage();
        readonly Image? _target;
        readonly Border _shade = new() { Background = Brushes.Black };
        readonly Border _ring = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9) };
        readonly TextBlock _number = Label(18, FontWeight.SemiBold);
        readonly TextBlock _primary = Label(11, FontWeight.Medium);
        readonly TextBlock _name = Label(12, FontWeight.SemiBold);
        readonly TextBlock _status = Label(11, FontWeight.Normal);
        readonly Border _check;
        readonly Border _tick;
        readonly Grid _footer;
        readonly Grid _header;
        bool _selected;
        string _title = string.Empty;
        string _currentName = string.Empty;

        internal DisplayTopologyItem Item { get; private set; } = null!;

        static Image CoverImage() {
            var image = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            return image;
        }

        static TextBlock Label(double size, FontWeight weight) => new() {
            Foreground = Brushes.White, FontSize = size, FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };

        static void Fade(Visual visual, int ms) {
            visual.Transitions = [new DoubleTransition {
                Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms)
            }];
        }

        internal Tile(SelectionPreview? preview, Action<DisplayTopologyItem> onClick) {
            _preview = preview;
            Padding = BorderThickness = new Thickness(0);
            MinWidth = MinHeight = 0;
            Background = Brushes.Transparent;
            CornerRadius = new CornerRadius(9);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            Cursor = new Cursor(StandardCursorType.Hand);

            var surface = new Grid { IsHitTestVisible = false };
            surface.Bind(Panel.BackgroundProperty, surface.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
            surface.Children.Add(_current);
            if (preview != null) {
                _target = CoverImage();
                _target.Opacity = 0;
                Fade(_target, 170);
                Fade(_current, 170);
                surface.Children.Add(_target);
            }
            Fade(_shade, 90);
            surface.Children.Add(_shade);

            var identity = new Border {
                Background = Glass, CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 1), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new StackPanel {
                    Orientation = Orientation.Horizontal, Spacing = 6, Children = { _number, _primary }
                }
            };
            _primary.Text = "主显示器";
            var icon = new PathIcon { Data = CheckmarkGlyph, Width = 12, Height = 12 };
            icon.Bind(ForegroundProperty, icon.GetResourceObservable("TextOnAccentFillColorPrimaryBrush"));
            _tick = new Border { CornerRadius = new CornerRadius(4), Child = icon };
            _tick.Bind(Border.BackgroundProperty, _tick.GetResourceObservable("AccentFillColorDefaultBrush"));
            Fade(_tick, 120);
            _check = new Border {
                Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center,
                Background = Glass, CornerRadius = new CornerRadius(4),
                Child = new Panel {
                    Children = {
                        new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(4) },
                        _tick
                    }
                }
            };
            Grid.SetColumn(_check, 1);
            _header = new Grid {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4,
                VerticalAlignment = VerticalAlignment.Top, Children = { identity, _check }
            };
            Grid.SetColumn(_status, 1);
            _status.Opacity = .9;
            _footer = new Grid {
                Background = BottomScrimBrush, ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 5, VerticalAlignment = VerticalAlignment.Bottom,
                Children = { _name, _status }
            };
            _name.Margin = new Thickness(9, 18, 0, 6);
            _status.Margin = new Thickness(0, 18, 9, 6);
            surface.Children.Add(_footer);
            surface.Children.Add(_header);
            var frame = new Border {
                CornerRadius = new CornerRadius(6), ClipToBounds = true,
                BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(45, 0, 0, 0) }),
                Margin = new Thickness(4), Child = surface
            };
            _ring.Bind(Border.BorderBrushProperty, _ring.GetResourceObservable("AccentFillColorDefaultBrush"));
            Fade(_ring, 120);
            Content = new Panel { Children = { frame, _ring } };
            Click += (_, _) => onClick(Item);
            PointerEntered += (_, _) => UpdateShade();
            PointerExited += (_, _) => UpdateShade();
            SizeChanged += (_, _) => UpdateDensity();
        }

        internal void Update(DisplayTopologyItem item, DisplayTopologySelectionMode mode, bool selected) {
            if (Item == item && _selected == selected) return;
            Item = item;
            IsEnabled = item.IsSelectable;
            _number.Text = item.Number.ToString();
            _title = $"显示器 {item.Number}" + (item.IsPrimary ? " · 主显示器" : "");
            _currentName = item.AssignedSceneName ?? (item.AssignedSceneId == null ? "原生桌面" : "已分配壁纸");
            _selected = selected;
            SetSelectionMode(mode);
            UpdateSelectionVisuals();
        }

        internal void SetSelectionMode(DisplayTopologySelectionMode mode) {
            _check.IsVisible = mode == DisplayTopologySelectionMode.Multiple && Item.IsSelectable;
            UpdateDensity();
        }

        internal void SetSelected(bool selected) {
            if (_selected == selected) return;
            _selected = selected;
            UpdateSelectionVisuals();
        }

        void UpdateDensity() {
            var compact = Bounds.Width < 120 || Bounds.Height < 80;
            _header.Margin = new Thickness(compact ? 4 : 8);
            _primary.IsVisible = Item.IsPrimary && !compact && Bounds.Width >= 154;
            _number.FontSize = compact ? 14 : 18;
            _footer.IsVisible = Bounds.Height >= 72 && Bounds.Width >= 84;
            _status.IsVisible = Bounds.Width >= 144 && !string.IsNullOrEmpty(_status.Text);
        }

        void UpdateShade() =>
            _shade.Opacity = !Item.IsSelectable ? .54 : IsPointerOver ? .02 : _selected ? 0 : .22;

        void UpdateSelectionVisuals() {
            var matching = _preview != null && _preview.SceneId == Item.AssignedSceneId;
            var pending = _preview != null && _selected && !matching;
            _name.Text = pending ? _preview!.Name : _currentName;
            _status.Text = matching ? _preview!.MatchingLabel : pending ? _preview!.SelectedLabel : null;
            _ring.Opacity = _tick.Opacity = _selected ? 1 : 0;
            _current.Opacity = pending ? 0 : 1;
            if (_target != null) _target.Opacity = pending ? 1 : 0;
            UpdateDensity();
            UpdateShade();

            var model = string.IsNullOrWhiteSpace(Item.Name) || Item.Name == $"显示器 {Item.Number}" ? "" : $" ({Item.Name})";
            var hz = Item.RefreshRateHz > 0 && double.IsFinite(Item.RefreshRateHz) ? $" · {Item.RefreshRateHz:0.##} Hz" : "";
            var detail = $"{_title}{model}\n{Item.Width} × {Item.Height}{hz} · 缩放 {Item.Scale:0%}\n当前：{_currentName}";
            if (pending) detail += $"\n{_status.Text}：{_name.Text}";
            ToolTip.SetTip(this, detail);
            AutomationProperties.SetName(this, $"{_title}，{(_selected ? "已选中" : "未选中")}，{_name.Text} {_status.Text}");
        }

        internal void SetImages(Bitmap? current, Bitmap? target) {
            _current.Source = current;
            if (_target != null) _target.Source = target;
        }
    }
}
