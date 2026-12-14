using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Shape;

// Small interior controls leave free-layout edge and corner handles available.
internal sealed class ShapeGizmo : Canvas, IGizmo<ShapeElement> {
    const double Hit = 22;
    readonly Border[] _grips = new Border[2];
    readonly Point[] _centers = new Point[2];
    readonly Cursor _cursor = new(StandardCursorType.Hand);
    ShapeElement _shape = null!;
    ShapeView _view = null!;
    GizmoContext _context = null!;
    GizmoReadout _readout = null!;

    public void Mount(ShapeElement target, GizmoContext context) {
        if (context.Selection.Count != 1 || context.Target is not ShapeView view)
            return;
        _shape = target;
        _view = view;
        _context = context;
        var accent = context.Host.TryFindResource("AccentFillColorDefaultBrush", out var resource) && resource is IBrush brush
            ? brush : Brushes.DodgerBlue;
        for (int i = 0; i < _grips.Length; i++) {
            var dot = new Border {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(i == 0 ? 6 : 2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = accent, BorderThickness = new Thickness(2), BorderBrush = Brushes.White,
                BoxShadow = new BoxShadows(new BoxShadow { Color = Color.FromArgb(110, 0, 0, 0), Blur = 4, OffsetY = 1 })
            };
            _grips[i] = new Border { Width = Hit, Height = Hit, Background = Brushes.Transparent, Cursor = _cursor, Child = dot };
            Children.Add(_grips[i]);
        }
        _readout = new GizmoReadout(context, accent);
        Children.Add(_readout);
        context.Visual = this;
        context.BeginGesture = Begin;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnChanged;
        Refresh();
    }

    public void Unmount() {
        if (_context != null) {
            _shape.PropertyChanged -= OnChanged;
            _context.GeometryChanged -= Refresh;
            _context.BeginGesture = null;
            _context.Visual = null;
            _view.Preview = null;
            foreach (var grip in _grips)
                grip.Cursor = null;
        }
        _cursor.Dispose();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    void Refresh() {
        Width = _context.OverlaySize.Width;
        Height = _context.OverlaySize.Height;
        var rect = _view.DrawingRect;
        var transform = _context.LocalToOverlay;
        var pose = _view.Preview ?? ShapePose.From(_shape);
        _grips[0].IsVisible = _grips[1].IsVisible = false;
        if (rect.Width <= 0 || rect.Height <= 0 || !transform.TryInvert(out _) ||
            new Vector(transform.M11, transform.M12).Length * rect.Width < 72 ||
            new Vector(transform.M21, transform.M22).Length * rect.Height < 72)
            return;

        switch (pose.Kind) {
            case ShapeKind.Rectangle:
                Position(0, new Point(rect.X + Math.Clamp(pose.CornerRadius, 0, ShapeAdjustment.MaxRadius(rect)), rect.Y + rect.Height / 4),
                    "水平拖动调整圆角 · Shift 按 4 DIP 吸附");
                break;
            case ShapeKind.Star:
                Position(0, ShapePose.EllipsePoint(rect, -90 + 180.0 / pose.Sides, pose.InnerRadiusRatio),
                    "拖动调整星形内径 · Shift 按 5% 吸附");
                break;
            case ShapeKind.Line:
                Position(0, rect.Center + pose.LineRay(rect) * ShapeAdjustment.LineGripRadius, "拖动旋转直线 · Shift 按 15° 吸附");
                break;
            case ShapeKind.Arc:
                Position(0, ShapePose.EllipsePoint(rect, pose.StartAngle, ShapeAdjustment.ArcGripRadius), "拖动旋转圆弧 · Shift 按 15° 吸附");
                Position(1, ShapePose.EllipsePoint(rect, pose.StartAngle + pose.SweepAngle, ShapeAdjustment.ArcGripRadius), "拖动调整扫掠角 · Shift 按 15° 吸附");
                break;
        }
    }

    void Position(int index, Point local, string tip) {
        var center = _context.ToOverlay(local);
        if (index > 0 && Point.Distance(center, _centers[0]) < Hit) {
            // A full turn and a zero sweep share an endpoint with the start.
            Vector inward = _context.ToOverlay(_view.DrawingRect.Center) - center;
            if (inward.Length > 0)
                center += inward * (Hit / inward.Length);
        }
        _centers[index] = center;
        var grip = _grips[index];
        grip.IsVisible = true;
        SetLeft(grip, center.X - Hit / 2);
        SetTop(grip, center.Y - Hit / 2);
        if (!Equals(ToolTip.GetTip(grip), tip)) {
            ToolTip.SetTip(grip, tip);
            AutomationProperties.SetName(grip, tip);
        }
    }

    IGizmoGesture? Begin(GizmoPointer pointer) {
        if (!_context.LocalToOverlay.TryInvert(out var inverse))
            return null;
        for (int i = _grips.Length - 1; i >= 0; i--) {
            if (_grips[i].IsVisible && _grips[i].Bounds.Width > 0 &&
                new Rect(_centers[i] - new Vector(Hit / 2, Hit / 2), new Size(Hit, Hit)).Contains(pointer.Position))
                return new Drag(this, i, pointer.Position, inverse);
        }
        return null;
    }

    sealed class Drag(ShapeGizmo owner, int index, Point origin, Matrix inverse) : IGizmoGesture {
        readonly ShapeAdjustment _edit = new(ShapePose.From(owner._shape), owner._view.DrawingRect, index == 1);
        bool _stale;

        public void Update(GizmoPointer pointer) {
            if (_stale || (pointer.Position == origin && owner._view.Preview == null))
                return;
            if (!_edit.Matches(owner._shape, owner._view.DrawingRect)) {
                _stale = true;
                Cancel();
                return;
            }
            Vector delta = pointer.Position.Transform(inverse) - origin.Transform(inverse);
            bool snap = pointer.Modifiers.HasFlag(KeyModifiers.Shift);
            if (_edit.Apply(delta, snap) is not { } preview)
                return;
            string label = preview.Kind switch {
                ShapeKind.Rectangle => $"圆角 {preview.CornerRadius:0.#} DIP",
                ShapeKind.Star => $"内径 {preview.InnerRadiusRatio:P0}",
                ShapeKind.Line => $"角度 {preview.LineAngle:0.#}°",
                ShapeKind.Arc when index == 0 => $"起始 {preview.StartAngle:0.#}°",
                _ => $"扫掠 {preview.SweepAngle:0.#}°"
            };
            owner._view.Preview = preview;
            owner.Refresh();
            owner._readout.Show(label, null, pointer.Position, owner._context.OverlaySize);
        }

        public void Complete(GizmoPointer pointer) {
            Update(pointer);
            if (!_stale && owner._view.Preview is { } pose) {
                var shape = owner._shape;
                switch (pose.Kind) {
                    case ShapeKind.Rectangle: shape.CornerRadius = pose.CornerRadius; break;
                    case ShapeKind.Star: shape.InnerRadiusRatio = pose.InnerRadiusRatio; break;
                    case ShapeKind.Line: shape.LineAngle = pose.LineAngle; break;
                    case ShapeKind.Arc when index == 0: shape.StartAngle = pose.StartAngle; break;
                    case ShapeKind.Arc: shape.SweepAngle = pose.SweepAngle; break;
                }
            }
            Cancel();
        }

        public void Cancel() {
            owner._readout.Hide();
            owner._view.Preview = null;
            owner.Refresh();
        }
    }
}
