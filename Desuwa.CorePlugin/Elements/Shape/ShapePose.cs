using Avalonia;

namespace Desuwa.CorePlugin.Elements.Shape;

// A drawing snapshot shared by the view and its handles. A gesture changes
// this one value on the active display, not the serialized ShapeElement.
internal readonly record struct ShapePose(ShapeKind Kind, int Sides, double CornerRadius,
    double InnerRadiusRatio, double LineAngle, double StartAngle, double SweepAngle) {
    internal static ShapePose From(ShapeElement element) => new(element.Kind,
        Math.Clamp(element.Sides, ShapeElement.MinSides, ShapeElement.MaxSides),
        element.CornerRadius, element.InnerRadiusRatio, element.LineAngle, element.StartAngle, element.SweepAngle);

    internal static Point EllipsePoint(Rect rect, double degrees, double radius = 1) {
        var radians = degrees * Math.PI / 180;
        return rect.Center + new Vector(rect.Width * Math.Cos(radians), rect.Height * Math.Sin(radians)) * (radius / 2);
    }

    internal Vector LineRay(Rect rect) {
        var rad = LineAngle * Math.PI / 180;
        var d = new Vector(Math.Cos(rad), Math.Sin(rad));
        var tx = Math.Abs(d.X) > 1e-9 ? rect.Width / (2 * Math.Abs(d.X)) : double.PositiveInfinity;
        var ty = Math.Abs(d.Y) > 1e-9 ? rect.Height / (2 * Math.Abs(d.Y)) : double.PositiveInfinity;
        return d * Math.Min(tx, ty);
    }
}
