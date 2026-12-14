using Avalonia;
using Avalonia.Input;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Shape;

internal sealed class ShapeGizmo() : InteriorGizmo<ShapeElement, ShapeView>(2) {
    protected override Rect DrawingRect => View.DrawingRect;
    protected override void ClearPreview() => View.Preview = null;
    protected override IGizmoGesture BeginDrag(int index, Point origin, Matrix inverse) =>
        new Drag(this, index, origin, inverse);

    protected override void PlaceGrips(Rect rect) {
        var pose = View.Preview ?? ShapePose.From(Model);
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

    sealed class Drag(ShapeGizmo owner, int index, Point origin, Matrix inverse) : IGizmoGesture {
        readonly ShapeAdjustment _edit = new(ShapePose.From(owner.Model), owner.View.DrawingRect, index == 1);
        bool _stale;

        public void Update(GizmoPointer pointer) {
            if (_stale || (pointer.Position == origin && owner.View.Preview == null))
                return;
            if (!_edit.Matches(owner.Model, owner.View.DrawingRect)) {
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
            owner.View.Preview = preview;
            owner.Refresh();
            owner.Readout.Show(label, null, pointer.Position, owner.Context.OverlaySize);
        }

        public void Complete(GizmoPointer pointer) {
            Update(pointer);
            if (!_stale && owner.View.Preview is { } pose) {
                var shape = owner.Model;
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
            owner.Readout.Hide();
            owner.View.Preview = null;
            owner.Refresh();
        }
    }
}
