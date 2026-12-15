using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Paint;

internal sealed class BrushGizmo : Canvas, IGizmo<BrushEditor> {
    enum Part { Start, End, Stop, Center, Origin, RadiusX, RadiusY, Pan, Zoom }
    readonly record struct Handle(Part Part, Point Position, int Stop);

    const double HitSize = 22;
    const double MarkerSize = 12;
    const int FixedChildren = 2;
    static readonly ScaleTransform HoverScale = new(1.2, 1.2);
    static readonly BoxShadows MarkerShadow = new(new BoxShadow {
        Blur = 4, OffsetY = 1, Color = Color.FromArgb(115, 0, 0, 0)
    });

    readonly List<Handle> _handles = [];
    readonly Cursor _move = new(StandardCursorType.SizeAll);
    readonly TextBlock _readoutText = new() {
        FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false, IsHitTestVisible = false, MinWidth = 96, Height = 28, ZIndex = 10,
        Padding = new Thickness(10, 0), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1)
    };

    Guides _guides = null!;
    BrushEditor _editor = null!;
    GizmoContext _context = null!;
    IBrush _accent = Brushes.DodgerBlue;
    BrushResolver? _slot;
    BrushSpec? _preview;
    BrushSpec? Current => _preview ?? _editor.Value;

    public void Mount(BrushEditor target, GizmoContext context) {
        _editor = target;
        _context = context;
        _slot = target.ResolveSlot?.Invoke(context.Target);
        _accent = Brush("AccentFillColorDefaultBrush", Brushes.DodgerBlue);
        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", Brushes.White);
        _readout.BorderBrush = _accent;
        _readoutText.Foreground = Brush("TextFillColorPrimaryBrush", Brushes.Black);
        _readout.Child = _readoutText;

        _guides = new Guides(this) { IsHitTestVisible = false, ZIndex = -1 };
        Children.Add(_guides);
        Children.Add(_readout);
        context.Visual = this;
        context.BeginGesture = Begin;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnChanged;
        target.SelectedStopChanged += Refresh;
        Refresh();
    }

    public void Unmount() {
        if (_context == null)
            return;
        SetPreview(null);
        _slot = null;
        _context.GeometryChanged -= Refresh;
        _editor.PropertyChanged -= OnChanged;
        _editor.SelectedStopChanged -= Refresh;
        _context.BeginGesture = null;
        _context.Visual = null;
        _readout.IsVisible = false;
        foreach (var child in Children) {
            if (child is Border border)
                border.Cursor = null;
        }
        Children.Clear();
        _handles.Clear();
        _move.Dispose();
        _context = null!;
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == BrushEditor.ValueProperty) {
            SetPreview(null);
            Refresh();
        }
    }

    void SetPreview(BrushSpec? value) {
        if (_preview == value)
            return;
        _preview = value;
        if (_context.Target is BrushSurface surface)
            surface.Value = value ?? _editor.Value;
        else if (_slot is { } slot) {
            slot.Preview(value);
            _context.Target.InvalidateVisual();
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
                    Add(Part.Start, Overlay(linear.Start), "起点 · 按 Shift 以 15° 吸附");
                    Add(Part.End, Separate(Overlay(linear.End), _handles[0].Position), "终点 · 按 Shift 以 15° 吸附");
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
        int excess = Children.Count - FixedChildren - _handles.Count;
        if (excess > 0)
            Children.RemoveRange(FixedChildren + _handles.Count, excess);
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
        int childIndex = FixedChildren + index;
        if (childIndex == Children.Count) {
            var visible = new Border {
                Width = MarkerSize, Height = MarkerSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(2),
                BoxShadow = MarkerShadow,
                RenderTransformOrigin = RelativePoint.Center
            };
            var hitTarget = new Border {
                Width = HitSize, Height = HitSize,
                Background = Brushes.Transparent,
                Cursor = _move,
                Child = visible
            };
            hitTarget.PointerEntered += (_, _) => visible.RenderTransform = HoverScale;
            hitTarget.PointerExited += (_, _) => visible.RenderTransform = null;
            Children.Add(hitTarget);
        }
        var marker = (Border)Children[childIndex];
        var inner = (Border)marker.Child!;
        if (!Equals(ToolTip.GetTip(marker), label))
            ToolTip.SetTip(marker, label);
        inner.CornerRadius = new CornerRadius(stop < 0 ? MarkerSize / 2 : 2);
        inner.BorderBrush = stop >= 0 && stop == _editor.SelectedStop ? _accent : Brushes.White;
        if (stop >= 0) {
            if (inner.Background is not SolidColorBrush solid || ReferenceEquals(solid, _accent))
                inner.Background = solid = new SolidColorBrush();
            solid.Color = color;
        } else {
            inner.Background = part == Part.Origin ? Brushes.Orange : _accent;
        }
        SetLeft(marker, position.X - HitSize / 2);
        SetTop(marker, position.Y - HitSize / 2);
    }

    void ShowReadout(string text, Point pointer) {
        _readoutText.Text = text;
        _readout.Measure(Size.Infinity);
        var w = Math.Max(_readout.MinWidth, _readout.DesiredSize.Width);
        var h = _readout.Height;
        SetLeft(_readout, Math.Clamp(pointer.X - w / 2, 0, Math.Max(0, Width - w)));
        SetTop(_readout, pointer.Y > h + 16 ? pointer.Y - h - 16 : pointer.Y + 16);
        _readout.IsVisible = true;
    }

    void HideReadout() => _readout.IsVisible = false;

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
            if (!new Rect(handle.Position - new Vector(HitSize / 2, HitSize / 2), new Size(HitSize, HitSize)).Contains(pointer.Position))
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
        static double Snap5(double value) => Math.Round(value * 20) / 20;
        static Point Shift(Point point, Vector delta) => new(Coordinate(point.X + delta.X), Coordinate(point.Y + delta.Y));
        static Point SnapPoint5(Point point) => new(Coordinate(Snap5(point.X)), Coordinate(Snap5(point.Y)));

        // Relative X and Y represent different distances on a non-square slot.
        static Point SnapAngle15(Point anchor, Point target, Size size) {
            var v = new Vector((target.X - anchor.X) * size.Width, (target.Y - anchor.Y) * size.Height);
            var len = v.Length;
            if (len < 1e-6)
                return target;
            const double step = 15 * Math.PI / 180;
            var angle = Math.Round(Math.Atan2(v.Y, v.X) / step) * step;
            return new Point(Coordinate(anchor.X + len * Math.Cos(angle) / size.Width),
                Coordinate(anchor.Y + len * Math.Sin(angle) / size.Height));
        }

        static string LinearReadout(Point startPoint, Point endPoint, Size size) {
            var v = new Vector((endPoint.X - startPoint.X) * size.Width, (endPoint.Y - startPoint.Y) * size.Height);
            var deg = Math.Round(((Math.Atan2(v.Y, v.X) * 180 / Math.PI) % 360 + 360) % 360);
            if (deg >= 360) deg = 0;
            return $"角度 {deg:0}° · {v.Length:0.#} DIP";
        }

        readonly Point _start = start;
        Point _previous = start;
        KeyModifiers _previousModifiers = KeyModifiers.None;

        public void Update(GizmoPointer pointer) {
            if ((pointer.Position == _previous && pointer.Modifiers == _previousModifiers) || owner._editor.Value != original)
                return;
            _previous = pointer.Position;
            _previousModifiers = pointer.Modifiers;
            var context = owner._context;
            var size = context.TargetSize;
            if (size.Width <= 0 || size.Height <= 0 || !context.LocalToOverlay.TryInvert(out var inverse))
                return;
            bool snap = (pointer.Modifiers & KeyModifiers.Shift) != 0;
            var pixels = pointer.Position - _start;
            var local = pointer.Position.Transform(inverse) - _start.Transform(inverse);
            var delta = new Vector(local.X / size.Width, local.Y / size.Height);
            var editor = owner._editor;
            int selected = -1;
            string? readout = null;
            BrushSpec next;

            if (handle.Part == Part.Stop && original is GradientSpec gradient) {
                var axis = gradient is LinearSpec linear ? owner.Overlay(linear.End) - owner.Overlay(linear.Start)
                    : owner._handles[1].Position - owner._handles[0].Position;
                double lengthSquared = axis.X * axis.X + axis.Y * axis.Y;
                if (lengthSquared < 1)
                    return;
                double offset = Math.Clamp(gradient.Stops[handle.Stop].Offset + (pixels.X * axis.X + pixels.Y * axis.Y) / lengthSquared, 0, 1);
                if (snap)
                    offset = Math.Clamp(Snap5(offset), 0, 1);
                readout = $"色标 {offset * 100:0}%";
                next = gradient with { Stops = BrushSpec.MoveStop(gradient.Stops, handle.Stop, offset, out selected) };
            } else {
                switch (original, handle.Part) {
                    case (LinearSpec l, Part.Start): {
                        var pt = Shift(l.Start, delta);
                        if (snap) pt = SnapAngle15(l.End, pt, size);
                        readout = LinearReadout(pt, l.End, size);
                        next = l with { Start = pt };
                        break;
                    }
                    case (LinearSpec l, Part.End): {
                        var pt = Shift(l.End, delta);
                        if (snap) pt = SnapAngle15(l.Start, pt, size);
                        readout = LinearReadout(l.Start, pt, size);
                        next = l with { End = pt };
                        break;
                    }
                    case (RadialSpec r, Part.Center): {
                        var center = Shift(r.Center, delta);
                        if (snap) center = SnapPoint5(center);
                        var moved = center - r.Center;
                        var origin = new Point(Coordinate(r.Origin.X + moved.X), Coordinate(r.Origin.Y + moved.Y));
                        readout = $"中心 {center.X * 100:0}%, {center.Y * 100:0}%";
                        next = r with { Center = center, Origin = origin };
                        break;
                    }
                    case (RadialSpec r, Part.Origin): {
                        var origin = Shift(r.Origin, delta);
                        if (snap) origin = SnapPoint5(origin);
                        readout = $"焦点 {origin.X * 100:0}%, {origin.Y * 100:0}%";
                        next = r with { Origin = origin };
                        break;
                    }
                    case (RadialSpec r, Part.RadiusX): {
                        var rx = Math.Clamp(r.RadiusX + delta.X, .001, 10);
                        if (snap) rx = Math.Clamp(Snap5(rx), .001, 10);
                        readout = $"半径 X {rx * 100:0}%";
                        next = r with { RadiusX = rx };
                        break;
                    }
                    case (RadialSpec r, Part.RadiusY): {
                        var ry = Math.Clamp(r.RadiusY - delta.Y, .001, 10);
                        if (snap) ry = Math.Clamp(Snap5(ry), .001, 10);
                        readout = $"半径 Y {ry * 100:0}%";
                        next = r with { RadiusY = ry };
                        break;
                    }
                    case (ImageSpec image, Part.Pan): {
                        var ox = Coordinate(image.OffsetX + delta.X);
                        var oy = Coordinate(image.OffsetY + delta.Y);
                        if (snap) {
                            ox = Coordinate(Snap5(ox));
                            oy = Coordinate(Snap5(oy));
                        }
                        readout = $"偏移 {ox * 100:0}%, {oy * 100:0}%";
                        next = image with { OffsetX = ox, OffsetY = oy };
                        break;
                    }
                    case (ImageSpec image, Part.Zoom): {
                        var zoom = Math.Clamp(image.Zoom * Math.Pow(2, (pixels.X - pixels.Y) / 160), .05, 20);
                        if (snap) zoom = Math.Clamp(Snap5(zoom), .05, 20);
                        readout = $"缩放 {zoom * 100:0}%";
                        next = image with { Zoom = zoom };
                        break;
                    }
                    default:
                        next = original;
                        break;
                }
            }

            // Keep live drags outside the bound document and its autosave snapshots.
            owner.SetPreview(next);
            owner.Refresh();
            if (readout != null)
                owner.ShowReadout(readout, pointer.Position);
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
            owner.HideReadout();
            owner.SetPreview(null);
            owner.Refresh();
        }
    }
}
