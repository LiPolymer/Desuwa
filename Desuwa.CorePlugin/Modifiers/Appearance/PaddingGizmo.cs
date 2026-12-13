using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Desuwa.Framework.Editing;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal sealed class PaddingGizmo : InsetGizmo<PaddingModifier, PaddingRuntime> {
    enum Edge { Left, Top, Right, Bottom }
    const double HandleSize = 22;
    readonly Border[] _handles = new Border[4];
    readonly TextBlock _value = new() {
        FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false, IsHitTestVisible = false, Width = 112, Height = 28,
        CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1)
    };

    protected override void CreateHandles() {
        var horizontal = new Cursor(StandardCursorType.SizeWestEast);
        var vertical = new Cursor(StandardCursorType.SizeNorthSouth);
        for (int i = 0; i < _handles.Length; i++) {
            bool side = (Edge)i is Edge.Left or Edge.Right;
            var handle = _handles[i] = new Border {
                Width = HandleSize, Height = HandleSize, Background = MediaBrushes.Transparent,
                Cursor = side ? horizontal : vertical,
                Child = new Border {
                    Width = side ? 10 : 20, Height = side ? 20 : 10,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Background = Accent, BorderBrush = MediaBrushes.White, BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(5)
                }
            };
            AutomationProperties.SetName(handle, $"{NameOf((Edge)i)}内边距");
            Children.Add(handle);
        }
        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", MediaBrushes.White);
        _readout.BorderBrush = Accent;
        _value.Foreground = Brush("TextFillColorPrimaryBrush", MediaBrushes.Black);
        _readout.Child = _value;
        Children.Add(_readout);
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

    void ShowValue(Edge edge, double value, Point pointer) {
        _value.Text = $"{NameOf(edge)} {value:0.##} DIP";
        SetLeft(_readout, Math.Clamp(pointer.X - _readout.Width / 2, 0, Math.Max(0, Width - _readout.Width)));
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
            return Math.Clamp(value, 0, AppearanceModifiers.MaxDip);
        }

        public void Update(GizmoPointer pointer) {
            var value = Value(pointer.Position);
            gizmo.Runtime.Padding = new Thickness(
                edge == Edge.Left ? value : _start.Left,
                edge == Edge.Top ? value : _start.Top,
                edge == Edge.Right ? value : _start.Right,
                edge == Edge.Bottom ? value : _start.Bottom);
            gizmo.UpdateHandles();
            gizmo.ShowValue(edge, value, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var target = gizmo.Target;
            if (target.Insets == _start) {
                var value = Value(pointer.Position);
                switch (edge) {
                    case Edge.Left: target.Left = value; break;
                    case Edge.Top: target.Top = value; break;
                    case Edge.Right: target.Right = value; break;
                    case Edge.Bottom: target.Bottom = value; break;
                }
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
