using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal struct MovementLimits {
    readonly Size _viewport;
    readonly Matrix _toOverlay;
    readonly Matrix _toParent;
    readonly bool _clampLocalMinZero;
    readonly Size? _localMaxSize;
    readonly Size _parentSize;
    Rect? _bounds;
    Rect? _localBounds;

    public MovementLimits(Size viewport, Matrix parentToOverlay, bool clampLocalMinZero = false, Size? localMaxSize = null, Size parentSize = default) {
        _viewport = viewport;
        _toOverlay = parentToOverlay;
        _toParent = parentToOverlay.Invert();
        _clampLocalMinZero = clampLocalMinZero;
        _localMaxSize = localMaxSize;
        _parentSize = parentSize;
    }

    public static MovementLimits For(ElementHost sampleHost, Size viewport, Matrix parentToOverlay) {
        bool nested = sampleHost.Context.Parent?.Parent != null;
        var resolvedViewport = ResolveContainerViewport(sampleHost);
        Size? localMaxSize = null;
        if (nested && sampleHost.Context.Parent?.Element is ContainerElement container &&
            container.ResolveOverflow(isRoot: false) != ContainerOverflow.Scroll) {
            localMaxSize = resolvedViewport;
        }
        var parentSize = resolvedViewport ?? (sampleHost.GetVisualParent() is { } p ? p.Bounds.Size : default);
        return new MovementLimits(viewport, parentToOverlay, nested, localMaxSize, parentSize);
    }

    static Size? ResolveContainerViewport(ElementHost sampleHost) {
        for (var ancestor = sampleHost.GetVisualParent(); ancestor != null; ancestor = ancestor.GetVisualParent()) {
            if (ancestor is ElementHost)
                break;
            if (ancestor is ScrollViewer scroll && scroll.Bounds.Width > 0 && scroll.Bounds.Height > 0) {
                var inner = scroll.Bounds.Size.Deflate(scroll.BorderThickness).Deflate(scroll.Padding);
                if (inner.Width > 0 && inner.Height > 0)
                    return inner;
            }
        }
        return sampleHost.GetVisualParent() is { Bounds: { Width: > 0, Height: > 0 } bounds } ? bounds.Size : null;
    }

    // A local Canvas preview must never become the origin of the next move.
    public void Include(ElementHost host, FreePlacement placement) {
        var local = placement.ResolveRect(_parentSize, host.Bounds.Size);
        _localBounds = _localBounds?.Union(local) ?? local;
        var bounds = local.TransformToAABB(_toOverlay);
        _bounds = _bounds?.Union(bounds) ?? bounds;
    }

    public readonly Vector Constrain(Vector overlayOffset) => ClampLocalDelta(Transform(Clamp(overlayOffset), _toParent));

    public readonly Vector ConstrainParent(Vector offset) {
        var overlay = Transform(offset, _toOverlay);
        var limited = Clamp(overlay);
        var parentDelta = limited == overlay ? offset : Transform(limited, _toParent);
        return ClampLocalDelta(parentDelta);
    }

    readonly Vector ClampLocalDelta(Vector delta) {
        if (!_clampLocalMinZero || _localBounds is not { } local)
            return delta;
        double minDx = -local.Left;
        double maxDx = _localMaxSize is { Width: > 0 } maxW ? maxW.Width - local.Right : double.PositiveInfinity;
        double minDy = -local.Top;
        double maxDy = _localMaxSize is { Height: > 0 } maxH ? maxH.Height - local.Bottom : double.PositiveInfinity;
        return new Vector(Clamp(delta.X, minDx, maxDx), Clamp(delta.Y, minDy, maxDy));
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
        if (_clampLocalMinZero) {
            double localRemaining = double.PositiveInfinity;
            if (direction.X < 0)
                localRemaining = Math.Min(localRemaining, slot.Left);
            else if (direction.X > 0 && _localMaxSize is { Width: > 0 } maxW)
                localRemaining = Math.Min(localRemaining, maxW.Width - slot.Right);
            if (direction.Y < 0)
                localRemaining = Math.Min(localRemaining, slot.Top);
            else if (direction.Y > 0 && _localMaxSize is { Height: > 0 } maxH)
                localRemaining = Math.Min(localRemaining, maxH.Height - slot.Bottom);
            if (!double.IsInfinity(localRemaining))
                limited = Math.Min(limited, length + Math.Max(0, localRemaining));
        }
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
