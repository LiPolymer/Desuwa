using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Paint;

internal sealed class BrushGizmo : Canvas, IGizmo<BrushEditor> {
    enum Part { Start, End, Stop, Center, Origin, RadiusX, RadiusY, Pan, Zoom }
    readonly record struct Handle(Part Part, Point Position, int Stop);
    readonly List<Handle> _handles = [];
    readonly Cursor _move = new(StandardCursorType.SizeAll);
    Guides _guides = null!;
    BrushEditor _editor = null!;
    GizmoContext _context = null!;
    BrushSpec? _preview;
    BrushSpec? Current => _preview ?? _editor.Value;

    public void Mount(BrushEditor target, GizmoContext context) {
        _editor = target;
        _context = context;
        _guides = new Guides(this) { IsHitTestVisible = false, ZIndex = -1 };
        Children.Add(_guides);
        context.Visual = this;
        context.BeginGesture = Begin;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnChanged;
        target.SelectedStopChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        _context.GeometryChanged -= Refresh;
        _editor.PropertyChanged -= OnChanged;
        _editor.SelectedStopChanged -= Refresh;
        _move.Dispose();
    }

    void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == BrushEditor.ValueProperty) {
            _preview = null;
            Refresh();
        }
    }

    Point Overlay(Point point) => _context.ToOverlay(new Point(point.X * _context.TargetSize.Width,
        point.Y * _context.TargetSize.Height));

    void Refresh() {
        Width = _context.OverlaySize.Width;
        Height = _context.OverlaySize.Height;
        _handles.Clear();
        if (_context.TargetSize is { Width: > 0, Height: > 0 } && _context.LocalToOverlay.TryInvert(out _)) {
            switch (Current) {
                case LinearSpec linear:
                    Add(Part.Start, Overlay(linear.Start), "起点");
                    Add(Part.End, Separate(Overlay(linear.End), _handles[0].Position), "终点");
                    AddStops(linear, linear.Start, linear.End);
                    break;
                case RadialSpec radial:
                    var center = Overlay(radial.Center);
                    var edge = radial.Center + new Vector(radial.RadiusX, 0);
                    Add(Part.Center, center, "中心");
                    Add(Part.RadiusX, Overlay(edge), "水平半径");
                    Add(Part.RadiusY, Overlay(radial.Center - new Vector(0, radial.RadiusY)), "垂直半径");
                    Add(Part.Origin, Separate(Overlay(radial.Origin), center), "焦点");
                    AddStops(radial, radial.Center, edge);
                    break;
                case ImageSpec image:
                    var anchor = Overlay(new Point(.5 + image.OffsetX, .5 + image.OffsetY));
                    Add(Part.Pan, anchor, "移动图片");
                    Add(Part.Zoom, anchor + new Vector(42, -42), "右上拖动放大，左下拖动缩小");
                    break;
            }
        }
        int excess = Children.Count - 1 - _handles.Count;
        if (excess > 0)
            Children.RemoveRange(_handles.Count, excess);
        _guides.Width = Width;
        _guides.Height = Height;
        _guides.InvalidateVisual();
    }

    // Concentric radial gradients still need two individually reachable handles.
    static Point Separate(Point point, Point from) => Point.Distance(point, from) < 16 ? point - new Vector(22, 0) : point;

    void AddStops(GradientSpec gradient, Point start, Point end) {
        var a = Overlay(start);
        Vector axis = Overlay(end) - a;
        var length = axis.Length;
        if (length < 1)
            return;
        var normal = new Vector(-axis.Y, axis.X) * (20 / length);
        for (int i = 0; i < gradient.Stops.Length; i++) {
            var stop = gradient.Stops[i];
            Add(Part.Stop, a + axis * stop.Offset + normal, "色标", i, stop.Color);
        }
    }

    void Add(Part part, Point position, string label, int stop = -1, Color color = default) {
        int index = _handles.Count;
        _handles.Add(new Handle(part, position, stop));
        if (index == Children.Count - 1) {
            Children.Insert(index, new Border {
                Width = 16, Height = 16, BorderBrush = Brushes.Black, BorderThickness = new Thickness(1),
                Cursor = _move,
                Child = new Border { BorderThickness = new Thickness(2), Background = new SolidColorBrush() }
            });
        }
        var marker = (Border)Children[index];
        var inner = (Border)marker.Child!;
        if (!Equals(ToolTip.GetTip(marker), label))
            ToolTip.SetTip(marker, label);
        marker.CornerRadius = inner.CornerRadius = new CornerRadius(stop < 0 ? 8 : 2);
        inner.BorderBrush = stop >= 0 && stop == _editor.SelectedStop ? Brushes.DodgerBlue : Brushes.White;
        ((SolidColorBrush)inner.Background!).Color = stop >= 0 ? color : part == Part.Origin ? Colors.Orange : Colors.DodgerBlue;
        SetLeft(marker, position.X - 8);
        SetTop(marker, position.Y - 8);
    }

    sealed class Guides(BrushGizmo owner) : Control {
        readonly Pen _dark = new(Brushes.Black, 3);
        readonly Pen _light = new(Brushes.White, 1);

        public override void Render(DrawingContext context) {
            var handles = owner._handles;
            if (handles.Count == 0)
                return;
            var start = handles[0].Position;
            int end = owner.Current is RadialSpec ? 3 : 1;
            for (int i = 1; i <= end; i++) {
                context.DrawLine(_dark, start, handles[i].Position);
                context.DrawLine(_light, start, handles[i].Position);
            }
        }
    }

    IGizmoGesture? Begin(GizmoPointer pointer) {
        for (int i = _handles.Count - 1; i >= 0; i--) {
            var handle = _handles[i];
            if (!new Rect(handle.Position - new Vector(8, 8), new Size(16, 16)).Contains(pointer.Position))
                continue;
            var gesture = new Drag(this, handle, pointer.Position, _editor.Value!, _editor.SelectedStop);
            if (handle.Stop >= 0)
                _editor.SelectedStop = handle.Stop;
            return gesture;
        }
        return null;
    }

    sealed class Drag(BrushGizmo owner, Handle handle, Point start, BrushSpec original, int selection) : IGizmoGesture {
        static double Coordinate(double value) => Math.Clamp(value, -10, 10);
        static Point Shift(Point point, Vector delta) => new(Coordinate(point.X + delta.X), Coordinate(point.Y + delta.Y));
        readonly Point _start = start;
        Point _previous = start;

        public void Update(GizmoPointer pointer) {
            if (pointer.Position == _previous || owner._editor.Value != original)
                return;
            _previous = pointer.Position;
            var context = owner._context;
            var size = context.TargetSize;
            if (size.Width <= 0 || size.Height <= 0 || !context.LocalToOverlay.TryInvert(out var inverse))
                return;
            var pixels = pointer.Position - _start;
            var local = pointer.Position.Transform(inverse) - _start.Transform(inverse);
            var delta = new Vector(local.X / size.Width, local.Y / size.Height);
            var editor = owner._editor;
            int selected = -1;
            BrushSpec next;
            if (handle.Part == Part.Stop && original is GradientSpec gradient) {
                var axis = gradient is LinearSpec linear ? owner.Overlay(linear.End) - owner.Overlay(linear.Start)
                    : owner._handles[1].Position - owner._handles[0].Position;
                double lengthSquared = axis.X * axis.X + axis.Y * axis.Y;
                if (lengthSquared < 1)
                    return;
                double offset = gradient.Stops[handle.Stop].Offset + (pixels.X * axis.X + pixels.Y * axis.Y) / lengthSquared;
                next = gradient with { Stops = BrushSpec.MoveStop(gradient.Stops, handle.Stop, Math.Clamp(offset, 0, 1), out selected) };
            } else {
                next = (original, handle.Part) switch {
                    (LinearSpec l, Part.Start) => l with { Start = Shift(l.Start, delta) },
                    (LinearSpec l, Part.End) => l with { End = Shift(l.End, delta) },
                    (RadialSpec r, Part.Center) => r with { Center = Shift(r.Center, delta), Origin = Shift(r.Origin, delta) },
                    (RadialSpec r, Part.Origin) => r with { Origin = Shift(r.Origin, delta) },
                    (RadialSpec r, Part.RadiusX) => r with { RadiusX = Math.Clamp(r.RadiusX + delta.X, .001, 10) },
                    (RadialSpec r, Part.RadiusY) => r with { RadiusY = Math.Clamp(r.RadiusY - delta.Y, .001, 10) },
                    (ImageSpec image, Part.Pan) => image with {
                        OffsetX = Coordinate(image.OffsetX + delta.X), OffsetY = Coordinate(image.OffsetY + delta.Y)
                    },
                    (ImageSpec image, Part.Zoom) => image with {
                        Zoom = Math.Clamp(image.Zoom * Math.Pow(2, (pixels.X - pixels.Y) / 160), .05, 20)
                    },
                    _ => original
                };
            }
            // Keep live drags outside the bound document and its autosave snapshots.
            owner._preview = next;
            if (owner._context.Target is BrushSurface surface)
                surface.Value = next;
            owner.Refresh();
            if (selected >= 0)
                editor.SelectedStop = selected;
        }

        public void Complete(GizmoPointer pointer) {
            Update(pointer);
            if (owner._preview is { } value && owner._editor.Value == original)
                owner._editor.Value = value;
            End();
        }

        public void Cancel() {
            if (owner._editor.Value == original)
                owner._editor.SelectedStop = selection;
            End();
        }

        void End() {
            owner._preview = null;
            if (owner._context.Target is BrushSurface surface)
                surface.Value = owner._editor.Value;
            owner.Refresh();
        }
    }
}
