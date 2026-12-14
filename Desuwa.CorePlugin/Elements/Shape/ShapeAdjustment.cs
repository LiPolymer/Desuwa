using Avalonia;

namespace Desuwa.CorePlugin.Elements.Shape;

// Pointer displacements are in the rendered shape's own coordinate system.
// Angular gestures keep a cumulative turn rather than choosing a new arc
// direction whenever the pointer crosses the negative X axis.
internal sealed class ShapeAdjustment(ShapePose start, Rect rect, bool sweep) {
    internal const double LineGripRadius = .63;
    internal const double ArcGripRadius = .68;
    double _rotation;

    internal bool Matches(ShapeElement element, Rect bounds) => rect == bounds && ShapePose.From(element) == start;

    internal static double MaxRadius(Rect rect) =>
        Math.Min(ShapeElement.MaxCornerRadius, Math.Min(rect.Width, rect.Height) / 2);

    internal ShapePose? Apply(Vector delta, bool snap) {
        double Round(double value, double unit) => snap ? Math.Round(value / unit) * unit : value;
        ShapePose preview;
        if (start.Kind == ShapeKind.Rectangle) {
            var max = MaxRadius(rect);
            double radius = Math.Clamp(Round(Math.Clamp(start.CornerRadius, 0, max) + delta.X, 4), 0, max);
            preview = start with { CornerRadius = radius };
        } else if (start.Kind == ShapeKind.Star) {
            Vector ray = ShapePose.EllipsePoint(rect, -90 + 180.0 / start.Sides) - rect.Center;
            double change = (delta.X * ray.X + delta.Y * ray.Y) / (ray.X * ray.X + ray.Y * ray.Y);
            double ratio = Math.Clamp(Round(start.InnerRadiusRatio + change, .05),
                ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio);
            preview = start with { InnerRadiusRatio = ratio };
        } else {
            bool line = start.Kind == ShapeKind.Line;
            double initial = line ? start.LineAngle : start.StartAngle + (sweep ? start.SweepAngle : 0);
            Vector v = line ? start.LineRay(rect) * LineGripRadius : ShapePose.EllipsePoint(rect, initial, ArcGripRadius) - rect.Center;
            v += delta;
            if (v.Length < 1)
                return null;
            double angle = Math.Atan2(line ? v.Y : v.Y / rect.Height, line ? v.X : v.X / rect.Width) * 180 / Math.PI;
            _rotation += Math.IEEERemainder(angle - initial - _rotation, 360);
            if (line) {
                double value = (Round(initial + _rotation, 15) % 360 + 360) % 360;
                preview = start with { LineAngle = value };
            } else if (!sweep) {
                double value = Round(initial + _rotation, 15) % 360;
                preview = start with { StartAngle = value };
            } else {
                double value = Math.Clamp(Round(start.SweepAngle + _rotation, 15), -360, 360);
                preview = start with { SweepAngle = value };
            }
        }
        return preview;
    }
}
