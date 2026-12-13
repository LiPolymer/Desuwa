using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal sealed class FreeCanvas(FreeArrangement layout) : Panel {
    readonly Dictionary<ElementHost, Rect> _previews = [];

    internal Size? FrozenExtent { get; set; }

    internal void SetPreview(ElementHost host, Rect rect) {
        _previews[host] = rect;
        InvalidateMeasure();
        InvalidateArrange();
    }

    internal void ClearPreview(ElementHost host) {
        if (_previews.Remove(host)) {
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    internal bool TryGetPreview(ElementHost host, out Rect rect) => _previews.TryGetValue(host, out rect);

    internal IArrangementViewport? Viewport => (Parent as ArrangementHost)?.Viewport;

    internal Size ResolveViewportSize() => Viewport is { } viewport
        ? Layouts.Viewport(viewport.MeasureConstraint, viewport.ViewportSize)
        : Bounds.Size;

    protected override Size MeasureOverride(Size availableSize) {
        var refSize = Viewport is { } viewport
            ? Layouts.Viewport(availableSize, viewport.MeasureConstraint)
            : availableSize;
        double right = 0, bottom = 0;

        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            var placement = layout.GetPlacement(host.Context.Element);
            double availW, availH;
            if (_previews.TryGetValue(host, out var preview)) {
                availW = Math.Max(FreePlacement.MinDimension, preview.Width);
                availH = Math.Max(FreePlacement.MinDimension, preview.Height);
            } else {
                availW = placement.HorizontalPin == HorizontalPin.Stretch && !double.IsInfinity(refSize.Width)
                    ? Math.Max(FreePlacement.MinDimension, refSize.Width - placement.Left - placement.Right)
                    : (placement.Width ?? double.PositiveInfinity);
                availH = placement.VerticalPin == VerticalPin.Stretch && !double.IsInfinity(refSize.Height)
                    ? Math.Max(FreePlacement.MinDimension, refSize.Height - placement.Top - placement.Bottom)
                    : (placement.Height ?? double.PositiveInfinity);
            }
            host.Measure(new Size(availW, availH));

            if (FrozenExtent is null) {
                var desired = host.DesiredSize;
                right = Math.Max(right, placement.HorizontalPin switch {
                    HorizontalPin.Left => placement.Left + desired.Width,
                    HorizontalPin.Right => placement.Right + desired.Width,
                    HorizontalPin.Center => Math.Abs(placement.OffsetX) * 2 + desired.Width,
                    HorizontalPin.Stretch => !double.IsInfinity(refSize.Width)
                        ? refSize.Width
                        : Math.Max(0, placement.Left) + Math.Max(0, placement.Right) + desired.Width,
                    _ => desired.Width
                });
                bottom = Math.Max(bottom, placement.VerticalPin switch {
                    VerticalPin.Top => placement.Top + desired.Height,
                    VerticalPin.Bottom => placement.Bottom + desired.Height,
                    VerticalPin.Center => Math.Abs(placement.OffsetY) * 2 + desired.Height,
                    VerticalPin.Stretch => !double.IsInfinity(refSize.Height)
                        ? refSize.Height
                        : Math.Max(0, placement.Top) + Math.Max(0, placement.Bottom) + desired.Height,
                    _ => desired.Height
                });
            }
        }

        return FrozenExtent ?? new Size(right, bottom);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            var rect = _previews.TryGetValue(host, out var preview)
                ? preview
                : layout.GetPlacement(host.Context.Element).ResolveRect(finalSize, host.DesiredSize);
            host.Arrange(rect);
        }
        return finalSize;
    }
}
