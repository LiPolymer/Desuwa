using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.CorePlugin.Sources.Files;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Folder;

internal sealed partial class FolderView : Grid, IElementView<FolderViewElement> {
    static readonly SolidColorBrush HitSurface = new(Color.FromArgb(1, 0, 0, 0));
    static readonly Size PreferredSize = new(640, 400);
    readonly Canvas _canvas = new() { Background = HitSurface };
    readonly Canvas _header = new() { Height = 34, ClipToBounds = true, IsVisible = false };
    readonly ScrollViewer _scroll;
    readonly TextBlock _notice = new() {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12), IsHitTestVisible = false
    };
    readonly FolderItems _items = new();
    readonly FolderLayout _layout = new();
    readonly Dictionary<int, FolderCell> _visible = [];
    readonly Stack<FolderCell> _pool = [];
    readonly List<int> _query = [];
    readonly List<int> _retire = [];
    DirectoryWatcher _watcher = null!;
    DirectoryWatcher.Feed? _feed;
    FileIcons _icons = null!;
    FolderViewElement _model = null!;
    bool _mounted;
    bool _layoutQueued;
    string? _status;
    readonly DispatcherTimer _errorTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public FolderView() {
        ClipToBounds = true;
        RowDefinitions = new RowDefinitions("Auto,*");
        _scroll = new ScrollViewer {
            Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false
        };
        SetRow(_scroll, 1);
        SetRow(_notice, 1);
        Children.Add(_header);
        Children.Add(_scroll);
        Children.Add(_notice);
        _errorTimer.Tick += (_, _) => { _errorTimer.Stop(); ShowStatus(); };
        _scroll.ScrollChanged += (_, e) => {
            if (!_mounted)
                return;
            if (e.ViewportDelta != default)
                QueueLayout();
            else if (e.OffsetDelta != default)
                Realize();
        };
        ActualThemeVariantChanged += (_, _) => { if (_mounted) ApplyTheme(); };
    }

    public void Mount(FolderViewElement element, ElementContext context) {
        _model = element;
        if (context.Purpose == ScenePurpose.Preview) {
            _notice.Text = "预览时隐藏文件夹内容";
            return;
        }
        Focusable = true;
        AttachInput();
        _icons = context.Services.Require<FileIcons>();
        _watcher = context.Services.Require<DirectoryWatcher>();
        _mounted = true;
        _model.PropertyChanged += OnSettings;
        ApplyTheme();
        Subscribe();
    }

    public void Unmount() {
        _mounted = false;
        _model.PropertyChanged -= OnSettings;
        _errorTimer.Stop();
        CancelInput();
        Unsubscribe();
        foreach (var cell in _visible.Values)
            cell.Release();
        _visible.Clear();
        _pool.Clear();
        _canvas.Children.Clear();
    }

    void Subscribe() {
        CancelInput();
        Unsubscribe();
        _scroll.Offset = default;
        var path = DirectoryWatcher.Normalize(_model.Path);
        AutomationProperties.SetName(this, $"文件夹视图 · {path}");
        if (path != null) {
            _feed = _watcher.Subscribe(path, OnSnapshot);
            if (_feed.Current is { } current) {
                OnSnapshot(_feed, current);
                return;
            }
        }
        _status = path == null ? "请选择有效的文件夹。" : "正在读取文件夹…";
        ShowStatus();
        Relayout();
    }

    void Unsubscribe() {
        if (_feed != null)
            _watcher.Unsubscribe(_feed, OnSnapshot);
        _feed = null;
        _items.Clear();
        _selected.Clear();
        _current = _anchor = null;
    }

    void OnSnapshot(DirectoryWatcher.Feed feed, DirectorySnapshot snapshot) {
        if (feed != _feed)
            return;
        _items.Refresh(_model, snapshot);
        _selected.RemoveWhere(key => !_items.Contains(key));
        if (_items.IndexOf(_current) < 0)
            _current = null;
        if (_items.IndexOf(_anchor) < 0)
            _anchor = null;
        if (_renaming != null && !_items.Contains(_renaming))
            EndRename(false);
        _status = snapshot.Error ?? (_items.Count == 0 ? "此文件夹为空。" : null);
        ShowStatus();
        Relayout();
    }

    void ShowStatus() {
        _notice.Text = _status;
        _notice.IsVisible = _status != null;
    }

    void Error(string message) {
        _notice.Text = message;
        _notice.IsVisible = true;
        _errorTimer.Stop();
        _errorTimer.Start();
    }

    void OnSettings(object? sender, PropertyChangedEventArgs args) {
        switch (args.PropertyName) {
            case nameof(FolderViewElement.Path):
                Subscribe();
                return;
            case nameof(FolderViewElement.Mode):
                CancelInput();
                _scroll.Offset = default;
                ApplyTheme();
                break;
            case nameof(FolderViewElement.Sort):
            case nameof(FolderViewElement.Descending):
            case nameof(FolderViewElement.Order):
                _items.Refresh(_model);
                break;
            case nameof(FolderViewElement.IsEnabled):
                if (!_model.IsEnabled)
                    CancelInput();
                return;
        }
        QueueLayout();
    }

    protected override Size MeasureOverride(Size availableSize) {
        var viewport = Layouts.Viewport(availableSize, PreferredSize);
        base.MeasureOverride(viewport);
        return viewport;
    }

    void ApplyTheme() {
        bool desktop = _model.Mode == FolderViewMode.Desktop;
        Background = desktop ? HitSurface : this.TryFindResource("LayerFillColorDefaultBrush", ActualThemeVariant, out var brush)
            && brush is IBrush fill ? fill : ActualThemeVariant == ThemeVariant.Dark ? Brushes.Black : Brushes.White;
        _notice.Foreground = desktop ? Brushes.White : null;
        _header.IsVisible = _model.Mode == FolderViewMode.Details;
    }

    void QueueLayout() {
        if (_layoutQueued)
            return;
        _layoutQueued = true;
        Dispatcher.UIThread.Post(() => {
            if (_mounted && _layoutQueued)
                Relayout();
        }, DispatcherPriority.Loaded);
    }

    Size Viewport {
        get {
            if (_scroll.Viewport is { Width: > 0, Height: > 0 } viewport)
                return viewport;
            var size = IsArrangeValid ? Bounds.Size : PreferredSize;
            return new Size(size.Width, Math.Max(1, size.Height - (_header.IsVisible ? _header.Height : 0)));
        }
    }

    void Relayout() {
        _layoutQueued = false;
        _layout.Update(_model, _items, Viewport);
        _canvas.Width = _layout.Extent.Width;
        _canvas.Height = _layout.Extent.Height;
        if (_header.IsVisible)
            UpdateHeader();
        Realize(rebind: true);
        PositionRename();
    }

    void Realize(bool rebind = false) {
        if (_header.IsVisible)
            PositionHeader();
        var viewport = new Rect(new Point(_scroll.Offset.X, _scroll.Offset.Y), Viewport);
        var region = viewport.Inflate(new Thickness(32));
        _retire.Clear();
        foreach (var index in _visible.Keys) {
            if (index >= _items.Count || !_layout.Bounds(index).Intersects(region))
                _retire.Add(index);
        }
        foreach (var index in _retire) {
            _visible.Remove(index, out var old);
            _canvas.Children.Remove(old!);
            old!.Release();
            if (_pool.Count < 64)
                _pool.Push(old);
        }
        _layout.Query(region, _query);
        foreach (int index in _query) {
            if (!_visible.TryGetValue(index, out var cell)) {
                cell = _pool.TryPop(out var cached) ? cached : new FolderCell(_icons);
                _canvas.Children.Add(cell);
                _visible.Add(index, cell);
            } else if (!rebind) {
                continue;
            }
            var bounds = _layout.Bounds(index);
            Canvas.SetLeft(cell, bounds.X);
            Canvas.SetTop(cell, bounds.Y);
            cell.Width = bounds.Width;
            cell.Height = bounds.Height;
            cell.Bind(_items.Entry(index), _model.Mode, _layout.IconSize, _model.ColumnWidths);
            SetState(index, cell);
        }
    }

    static readonly (string Name, FolderSort Sort)[] Columns = [
        ("名称", FolderSort.Name), ("修改日期", FolderSort.Modified), ("类型", FolderSort.Type), ("大小", FolderSort.Size)
    ];

    void UpdateHeader() {
        if (_header.Children.Count == 0) {
            for (int i = 0; i < Columns.Length; i++) {
                var index = i;
                var indicator = new FluentIcon { FontSize = 10, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
                DockPanel.SetDock(indicator, Dock.Right);
                var button = new Button {
                    Background = Brushes.Transparent, BorderThickness = default, Height = 34,
                    Padding = new Thickness(8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new DockPanel { Children = {
                        indicator,
                        new TextBlock { Text = Columns[i].Name, TextTrimming = TextTrimming.CharacterEllipsis }
                    } }
                };
                button.Click += (_, _) => {
                    var sort = Columns[index].Sort;
                    _model.Descending = _model.Sort == sort && !_model.Descending;
                    _model.Sort = sort;
                    Focus();
                };
                var grip = new Border { Width = 7, Height = 34, Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.SizeWestEast),
                    Child = new Border { Width = 1, Margin = new Thickness(0, 5), Background = Brushes.Gray, Opacity = 0.5 } };
                double start = 0;
                grip.PointerPressed += (_, e) => {
                    if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
                        return;
                    start = e.GetPosition(_header).X - _model.ColumnWidths[index];
                    e.Pointer.Capture(grip);
                    e.Handled = true;
                };
                grip.PointerMoved += (_, e) => {
                    if (e.Pointer.Captured != grip)
                        return;
                    var widths = _model.ColumnWidths.ToArray();
                    widths[index] = Math.Clamp(Math.Round(e.GetPosition(_header).X - start), 64, 16384);
                    _model.ColumnWidths = widths;
                };
                grip.PointerReleased += (_, e) => e.Pointer.Capture(null);
                _header.Children.Add(button);
                _header.Children.Add(grip);
            }
        }
        for (int i = 0; i < Columns.Length; i++) {
            var button = (Button)_header.Children[2 * i];
            button.Width = _model.ColumnWidths[i] - 7;
            var (name, sort) = Columns[i];
            var icon = (FluentIcon)((DockPanel)button.Content!).Children[0];
            bool active = _model.Sort == sort;
            icon.IsVisible = active;
            icon.Icon = _model.Descending ? Icon.ChevronDown : Icon.ChevronUp;
            AutomationProperties.SetName(button, active ? $"{name}（{(_model.Descending ? "降序" : "升序")}）" : name);
        }
    }

    void PositionHeader() {
        double left = -_scroll.Offset.X;
        foreach (var control in _header.Children) {
            Canvas.SetLeft(control, left);
            left += control.Width;
        }
    }
}
