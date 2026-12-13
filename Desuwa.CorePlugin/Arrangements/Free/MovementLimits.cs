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

    // Resizing keeps the opposite edge stationary. Allow shrinking even if the
    // original slot is clipped, but never extend it farther outside the display.
    public readonly Rect Resize(Rect start, int horizontal, int vertical, Vector overlayOffset) {
        var delta = Transform(overlayOffset, _toParent);
        var result = start;
        if (horizontal != 0 && delta.X != 0) {
            var width = ResizeLength(start.Width, horizontal * delta.X, start, new Vector(horizontal, 0));
            var x = horizontal < 0 ? start.X + (start.Width - width) : start.X;
            result = new Rect(x, start.Y, width, start.Height);
        }
        if (vertical != 0 && delta.Y != 0) {
            var height = ResizeLength(start.Height, vertical * delta.Y, result, new Vector(0, vertical));
            var y = vertical < 0 ? start.Y + (start.Height - height) : start.Y;
            result = new Rect(result.X, y, result.Width, height);
        }
        return result;
    }

    readonly double ResizeLength(double length, double change, Rect slot, Vector direction) {
        var requested = Math.Clamp(length + change, FreePlacement.MinDimension, FreePlacement.MaxDimension);
        if (requested <= length)
            return requested;
        var axis = Transform(direction, _toOverlay);
        var bounds = slot.TransformToAABB(_toOverlay);
        var maximum = Math.Min(
            Remaining(axis.X, bounds.Left, _viewport.Width - bounds.Right),
            Remaining(axis.Y, bounds.Top, _viewport.Height - bounds.Bottom));
        var limited = Math.Min(requested, length + Math.Max(0, maximum));
        // An empty Auto slot may not even have room for the minimum fixed size.
        return limited < FreePlacement.MinDimension ? length : limited;
    }

    static double Remaining(double scale, double before, double after) => scale switch {
        > 0 => after / scale,
        < 0 => before / -scale,
        _ => double.PositiveInfinity
    };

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
