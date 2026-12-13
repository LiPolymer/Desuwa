using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

// Canvas normally reports no desired size. Report the committed content extent to
// the surrounding scroll viewer, without letting a drag preview move the viewport.
internal sealed class FreeCanvas(FreeArrangement layout) : Canvas {
    internal Size? FrozenExtent { get; set; }

    protected override Size MeasureOverride(Size availableSize) {
        base.MeasureOverride(availableSize);
        if (FrozenExtent is { } extent)
            return extent;
        double right = 0, bottom = 0;
        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            var placement = layout.GetPlacement(host.Context.Element);
            right = Math.Max(right, placement.X + host.DesiredSize.Width);
            bottom = Math.Max(bottom, placement.Y + host.DesiredSize.Height);
        }
        return new Size(right, bottom);
    }
}
