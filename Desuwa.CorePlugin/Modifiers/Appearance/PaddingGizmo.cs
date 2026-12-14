using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal sealed class PaddingGizmo : InsetGizmo<PaddingModifier, PaddingRuntime> {
    enum Edge { Left, Top, Right, Bottom }
    const double HandleSize = 22;
    static readonly BoxShadows RestShadow = new(new BoxShadow { Blur = 4, OffsetY = 1, Color = Color.FromArgb(48, 0, 0, 0) });
    static readonly BoxShadows HoverShadow = new(new BoxShadow { Blur = 8, Spread = 1, OffsetY = 1, Color = Color.FromArgb(72, 0, 0, 0) });
    static readonly BoxShadows ReadoutShadow = new(new BoxShadow { Blur = 10, OffsetY = 2, Color = Color.FromArgb(40, 0, 0, 0) });
    static readonly ScaleTransform HoverScale = new(1.15, 1.15);

    readonly Border[] _handles = new Border[4];
    readonly TextBlock _value = new() {
        FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false, IsHitTestVisible = false, MinWidth = 96, Height = 28,
        Padding = new Thickness(10, 0), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
        BoxShadow = ReadoutShadow
    };
    Cursor? _horizontalCursor;
    Cursor? _verticalCursor;

    protected override void CreateHandles() {
        _horizontalCursor = new Cursor(StandardCursorType.SizeWestEast);
        _verticalCursor = new Cursor(StandardCursorType.SizeNorthSouth);
        for (int i = 0; i < _handles.Length; i++) {
            bool side = (Edge)i is Edge.Left or Edge.Right;
            var pill = new Border {
                Width = side ? 10 : 20, Height = side ? 20 : 10,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Accent, BorderBrush = MediaBrushes.White, BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(5), BoxShadow = RestShadow,
                RenderTransformOrigin = RelativePoint.Center
            };
            var handle = _handles[i] = new Border {
                Width = HandleSize, Height = HandleSize, Background = MediaBrushes.Transparent,
                Cursor = side ? _horizontalCursor : _verticalCursor,
                Child = pill
            };
            handle.PointerEntered += OnHandlePointerEntered;
            handle.PointerExited += OnHandlePointerExited;
            AutomationProperties.SetName(handle, $"{NameOf((Edge)i)}内边距");
            ToolTip.SetTip(handle, "拖动调整内边距（按住 Shift 对称，按住 Alt 四边同步）");
            Children.Add(handle);
        }
        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", MediaBrushes.White);
        _readout.BorderBrush = Accent;
        _value.Foreground = Brush("TextFillColorPrimaryBrush", MediaBrushes.Black);
        _readout.Child = _value;
        Children.Add(_readout);
    }

    protected override void DisposeHandles() {
        for (int i = 0; i < _handles.Length; i++) {
            if (_handles[i] is { } handle) {
                handle.PointerEntered -= OnHandlePointerEntered;
                handle.PointerExited -= OnHandlePointerExited;
                handle.Cursor = null;
            }
        }
        _horizontalCursor?.Dispose();
        _horizontalCursor = null;
        _verticalCursor?.Dispose();
        _verticalCursor = null;
    }

    static void OnHandlePointerEntered(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border pill }) {
            pill.BoxShadow = HoverShadow;
            pill.RenderTransform = HoverScale;
        }
    }

    static void OnHandlePointerExited(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border pill }) {
            pill.BoxShadow = RestShadow;
            pill.RenderTransform = null;
        }
    }

    static string NameOf(Edge edge) => edge switch {
        Edge.Left => "左", Edge.Top => "上", Edge.Right => "右", _ => "下"
    };

    protected override void UpdateHandles() {
        var size = Context.TargetSize;
        var padding = Runtime.Padding;
        var left = Math.Min(padding.Left, size.Width);
        var right = Math.Max(left, size.Width - padding.Right);
        var top = Math.Min(padding.Top, size.Height);
        var bottom = Math.Max(top, size.Height - padding.Bottom);
        var center = new Point((left + right) / 2, (top + bottom) / 2);
        var l = Context.ToOverlay(new Point(left, center.Y));
        var r = Context.ToOverlay(new Point(right, center.Y));
        var t = Context.ToOverlay(new Point(center.X, top));
        var b = Context.ToOverlay(new Point(center.X, bottom));
        // Stagger coincident handles so a fully consumed content area can be opened again.
        var dy = Point.Distance(r, l) < 2 * HandleSize ? HandleSize : 0;
        var dx = Point.Distance(b, t) < 2 * HandleSize ? HandleSize : 0;
        Position(Edge.Left, l.X, l.Y - dy);
        Position(Edge.Right, r.X, r.Y + dy);
        Position(Edge.Top, t.X + dx, t.Y);
        Position(Edge.Bottom, b.X - dx, b.Y);
    }

    void Position(Edge edge, double x, double y) {
        var handle = _handles[(int)edge];
        SetLeft(handle, x - HandleSize / 2);
        SetTop(handle, y - HandleSize / 2);
    }

    protected override IGizmoGesture? BeginGesture(GizmoPointer pointer) {
        for (int i = _handles.Length - 1; i >= 0; i--) {
            if (_handles[i].Bounds.Contains(pointer.Position) && Context.LocalToOverlay.TryInvert(out var inverse))
                return new Drag(this, (Edge)i, inverse, pointer.Position);
        }
        return null;
    }

    void ShowValue(string label, Point pointer) {
        _value.Text = label;
        _readout.Measure(Size.Infinity);
        var width = Math.Max(_readout.MinWidth, _readout.DesiredSize.Width);
        SetLeft(_readout, Math.Clamp(pointer.X - width / 2, 0, Math.Max(0, Width - width)));
        SetTop(_readout, pointer.Y > _readout.Height + 16 ? pointer.Y - _readout.Height - 16 : pointer.Y + 16);
        _readout.IsVisible = true;
    }

    // Preview only on this display; Escape or capture loss never writes a partial value to the model.
    sealed class Drag(PaddingGizmo gizmo, Edge edge, Matrix inverse, Point origin) : IGizmoGesture {
        readonly Thickness _start = gizmo.Target.Insets;
        readonly Point _anchor = origin.Transform(inverse);

        double Value(Point point) {
            var delta = point.Transform(inverse) - _anchor;
            var value = edge switch {
                Edge.Left => _start.Left + delta.X,
                Edge.Top => _start.Top + delta.Y,
                Edge.Right => _start.Right - delta.X,
                _ => _start.Bottom - delta.Y
            };
            return Math.Round(Math.Clamp(value, 0, AppearanceModifiers.MaxDip), 2);
        }

        (Thickness Padding, string Label) Compute(GizmoPointer pointer) {
            var value = Value(pointer.Position);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Alt))
                return (new Thickness(value), $"四边 {value:0.##} DIP");
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) {
                return edge is Edge.Left or Edge.Right
                    ? (new Thickness(value, _start.Top, value, _start.Bottom), $"左右 {value:0.##} DIP")
                    : (new Thickness(_start.Left, value, _start.Right, value), $"上下 {value:0.##} DIP");
            }
            var padding = new Thickness(
                edge == Edge.Left ? value : _start.Left,
                edge == Edge.Top ? value : _start.Top,
                edge == Edge.Right ? value : _start.Right,
                edge == Edge.Bottom ? value : _start.Bottom);
            return (padding, $"{NameOf(edge)} {value:0.##} DIP");
        }

        public void Update(GizmoPointer pointer) {
            var (padding, label) = Compute(pointer);
            gizmo.Runtime.Padding = padding;
            gizmo.UpdateHandles();
            gizmo.ShowValue(label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var target = gizmo.Target;
            if (target.Insets == _start) {
                var (next, _) = Compute(pointer);
                if (next.Left != _start.Left) target.Left = next.Left;
                if (next.Top != _start.Top) target.Top = next.Top;
                if (next.Right != _start.Right) target.Right = next.Right;
                if (next.Bottom != _start.Bottom) target.Bottom = next.Bottom;
            }
            Cancel();
        }

        public void Cancel() {
            gizmo._readout.IsVisible = false;
            gizmo.Runtime.Update(gizmo.Target);
            gizmo.UpdateHandles();
        }
    }
}
