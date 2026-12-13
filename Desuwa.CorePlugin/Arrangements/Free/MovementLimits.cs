using Avalonia;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal struct MovementLimits {
    readonly Size _viewport;
    readonly Matrix _toOverlay;
    readonly Matrix _toParent;
    Rect? _bounds;

    public MovementLimits(Size viewport, Matrix parentToOverlay) {
        _viewport = viewport;
        _toOverlay = parentToOverlay;
        _toParent = parentToOverlay.Invert();
    }

    // A local Canvas preview must never become the origin of the next move.
    public void Include(ElementHost host, FreePlacement placement) {
        var bounds = new Rect(placement.Position, host.Bounds.Size).TransformToAABB(_toOverlay);
        _bounds = _bounds?.Union(bounds) ?? bounds;
    }

    public readonly Vector Constrain(Vector overlayOffset) => Transform(Clamp(overlayOffset), _toParent);

    public readonly Vector ConstrainParent(Vector offset) {
        var overlay = Transform(offset, _toOverlay);
        var limited = Clamp(overlay);
        return limited == overlay ? offset : Transform(limited, _toParent);
    }

    // Displacements use only the linear part of the transform, not its translation.
    static Vector Transform(Vector offset, Matrix matrix) => new(
        offset.X * matrix.M11 + offset.Y * matrix.M21,
        offset.X * matrix.M12 + offset.Y * matrix.M22);

    readonly Vector Clamp(Vector offset) {
        var bounds = _bounds!.Value;
        return new Vector(
            Clamp(offset.X, -bounds.Left, _viewport.Width - bounds.Right),
            Clamp(offset.Y, -bounds.Top, _viewport.Height - bounds.Bottom));
    }

    // An oversized group can slide between its two edges. Include zero so an
    // already clipped selection doesn't jump when clicked or moved on one axis.
    static double Clamp(double delta, double first, double last) =>
        Math.Clamp(delta, Math.Min(0, Math.Min(first, last)), Math.Max(0, Math.Max(first, last)));
}
