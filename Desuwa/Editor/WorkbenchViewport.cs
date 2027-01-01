using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

internal sealed class WorkbenchViewport : IDisposable {
    readonly Border _stage;
    readonly Viewbox _viewbox;
    readonly Border _surfaceHost;
    readonly SceneSurface _surface;
    readonly Action _changed;
    readonly Func<bool> _busy;
    readonly MatrixTransform _transform = new();
    readonly ComboBox _resolution = new() { MinWidth = 122, FontSize = 12 };
    readonly TextBlock _percentage = new() {
        Text = "100%", Width = 44, FontSize = 12, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button _out = Command(Icon.ZoomOut, "缩小");
    readonly Button _in = Command(Icon.ZoomIn, "放大");
    readonly Button _fit = Command(Icon.FullScreenMaximize, "适应窗口");
    readonly Button _center = new() { Content = "居中", Padding = new Thickness(7, 3), FontSize = 12 };
    Vector _offset;
    IPointer? _pointer;
    Point _start;
    Vector _initialOffset;

    internal WorkbenchViewport(Border stage, Viewbox viewbox, Border surfaceHost, SceneSurface surface,
        Size nativeSize, Action changed, Func<bool> busy) {
        _stage = stage;
        _viewbox = viewbox;
        _surfaceHost = surfaceHost;
        _surface = surface;
        _changed = changed;
        _busy = busy;
        stage.ClipToBounds = true;
        viewbox.RenderTransformOrigin = RelativePoint.Center;
        viewbox.RenderTransform = _transform;
        AddSize(nativeSize, "原始 ");
        foreach (var size in new Size[] { new(1280, 720), new(1920, 1080), new(2560, 1440), new(3840, 2160),
                     new(3440, 1440), new(1080, 1920), new(1080, 1080) })
            if (size != nativeSize) AddSize(size);
        _resolution.SelectedIndex = 0;
        Resize(nativeSize);
        ToolTip.SetTip(_resolution, "模拟分辨率");
        AutomationProperties.SetName(_resolution, "模拟分辨率");
        ToolTip.SetTip(_center, "平移回中心（按住鼠标中键拖动平移）");
        ToolTip.SetTip(_percentage, "相对于适应窗口的缩放比例（Ctrl + 滚轮）");
        Toolbar = new StackPanel {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false, Children = { _out, _percentage, _in, _center, _fit, _resolution }
        };
        _out.Click += ZoomOut;
        _in.Click += ZoomIn;
        _center.Click += Center;
        _fit.Click += FitClicked;
        _resolution.SelectionChanged += ResolutionChanged;
        stage.AddHandler(InputElement.PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        stage.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        stage.PointerMoved += Move;
        stage.PointerReleased += Release;
        stage.PointerCaptureLost += Lost;
    }

    internal Control Toolbar { get; }
    internal double Zoom { get; private set; } = 1;
    internal bool IsPanning => _pointer != null;
    internal bool Enabled {
        get => Toolbar.IsEnabled;
        set {
            if (!value) Cancel();
            Toolbar.IsEnabled = value;
        }
    }

    static Button Command(Icon icon, string title) {
        var button = new Button { Content = new FluentIcon { Icon = icon, FontSize = 16 }, Padding = new Thickness(6) };
        ToolTip.SetTip(button, title);
        AutomationProperties.SetName(button, title);
        return button;
    }

    void AddSize(Size size, string prefix = "") => _resolution.Items.Add(new ComboBoxItem {
        Content = $"{prefix}{size.Width} × {size.Height}", Tag = size
    });

    void Resize(Size size) {
        _surfaceHost.Width = _surface.Width = size.Width;
        _surfaceHost.Height = _surface.Height = size.Height;
    }

    internal void SetResolution(Size size) {
        if (!(size.Width > 0 && size.Height > 0 && double.IsFinite(size.Width) && double.IsFinite(size.Height)))
            throw new ArgumentOutOfRangeException(nameof(size));
        int index = 0;
        while (index < _resolution.Items.Count &&
               _resolution.Items[index] is ComboBoxItem { Tag: Size preset } && preset != size) index++;
        if (index == _resolution.Items.Count) AddSize(size);
        if (_resolution.SelectedIndex != index) {
            _resolution.SelectionChanged -= ResolutionChanged;
            _resolution.SelectedIndex = index;
            _resolution.SelectionChanged += ResolutionChanged;
        }
        Resize(size);
        Fit();
    }

    void ResolutionChanged(object? sender, SelectionChangedEventArgs e) {
        if (_resolution.SelectedItem is not ComboBoxItem { Tag: Size size }) return;
        if (_busy() || IsPanning) {
            _resolution.SelectionChanged -= ResolutionChanged;
            if (e.RemovedItems.Count > 0) _resolution.SelectedItem = e.RemovedItems[0];
            _resolution.SelectionChanged += ResolutionChanged;
            return;
        }
        Resize(size);
        Fit();
    }

    internal void Fit() {
        Cancel();
        Apply(1, default);
    }

    void Apply(double zoom, Vector offset) {
        if (zoom != Zoom) _percentage.Text = $"{zoom * 100:0}%";
        Zoom = zoom;
        _offset = offset;
        _transform.Matrix = new Matrix(zoom, 0, 0, zoom, offset.X, offset.Y);
        _changed();
    }

    void ZoomBy(double factor, Vector pivot = default) {
        if (_busy() || IsPanning) return;
        double next = Math.Clamp(Zoom * factor, .1, 8);
        if (next != Zoom) Apply(next, pivot + (_offset - pivot) * (next / Zoom));
    }

    void ZoomIn(object? sender, RoutedEventArgs e) => ZoomBy(1.25);
    void ZoomOut(object? sender, RoutedEventArgs e) => ZoomBy(.8);
    void Center(object? sender, RoutedEventArgs e) {
        if (!_busy() && !IsPanning) Apply(Zoom, default);
    }
    void FitClicked(object? sender, RoutedEventArgs e) {
        if (!_busy() && !IsPanning) Fit();
    }

    // The transparent input border is a direct sibling. Fixture controls live inside
    // overlay layers. Use the allocated slot, including letterboxing, before transforms.
    bool Inside(PointerEventArgs e, out Vector pivot) {
        pivot = default;
        if (!Enabled || IsPanning || _viewbox.Parent is not Grid grid) return false;
        if (e.Source != grid && e.Source != _stage && e.Source != _viewbox &&
            (e.Source is not Control source || source.Parent != grid || source is not (Border or Canvas))) return false;
        var position = e.GetPosition(grid);
        pivot = position - _viewbox.Bounds.Center;
        return new Rect(grid.Bounds.Size).Deflate(_viewbox.Margin).Contains(position);
    }

    void Wheel(object? sender, PointerWheelEventArgs e) {
        if ((e.KeyModifiers & KeyModifiers.Control) == 0 || e.Delta.Y == 0 || !Inside(e, out var pivot)) return;
        ZoomBy(Math.Pow(1.25, e.Delta.Y), pivot);
        e.Handled = true;
    }

    void Press(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(_stage).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed ||
            !Inside(e, out _) || _busy()) return;
        _start = e.GetPosition(_stage);
        _initialOffset = _offset;
        _surface.PreviewPointer(null);
        _pointer = e.Pointer;
        e.Pointer.Capture(_stage);
        if (e.Pointer.Captured != _stage) _pointer = null;
        e.Handled = true;
    }

    void Move(object? sender, PointerEventArgs e) {
        if (e.Pointer != _pointer) return;
        Apply(Zoom, _initialOffset + (e.GetPosition(_stage) - _start));
        e.Handled = true;
    }

    void Release(object? sender, PointerReleasedEventArgs e) {
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Middle) return;
        EndPan();
        e.Handled = true;
    }

    void Lost(object? sender, PointerCaptureLostEventArgs e) {
        if (e.Pointer == _pointer && e.Pointer.Captured != _stage) Cancel();
    }

    internal void Cancel() {
        if (!IsPanning) return;
        EndPan();
        Apply(Zoom, _initialOffset);
    }

    void EndPan() {
        var pointer = _pointer;
        _pointer = null;
        if (pointer?.Captured == _stage) pointer.Capture(null);
    }

    public void Dispose() {
        Enabled = false;
        _stage.RemoveHandler(InputElement.PointerWheelChangedEvent, Wheel);
        _stage.RemoveHandler(InputElement.PointerPressedEvent, Press);
        _stage.PointerMoved -= Move;
        _stage.PointerReleased -= Release;
        _stage.PointerCaptureLost -= Lost;
        _out.Click -= ZoomOut;
        _in.Click -= ZoomIn;
        _center.Click -= Center;
        _fit.Click -= FitClicked;
        _resolution.SelectionChanged -= ResolutionChanged;
        _viewbox.RenderTransform = null;
    }
}
