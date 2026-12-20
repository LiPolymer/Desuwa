using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreeArrangementPresenter(FreeArrangement arrangement)
    : ArrangementPresenter<FreeArrangement, FreePlacement>(arrangement) {
    public override Panel Panel { get; } = new FreeCanvas(arrangement);

    protected override void ApplyPlacement(ElementHost child, FreePlacement placement) {
        ApplyDimensions(child, placement);
        Panel.InvalidateMeasure();
        Panel.InvalidateArrange();
    }

    internal static void ApplyDimensions(ElementHost child, FreePlacement placement) {
        child.Width = placement.HorizontalPin == HorizontalPin.Stretch
            ? double.NaN
            : (placement.Width ?? double.NaN);
        child.Height = placement.VerticalPin == VerticalPin.Stretch
            ? double.NaN
            : (placement.Height ?? double.NaN);
    }

    protected override void ClearPlacement(ElementHost child) {
        if (Panel is FreeCanvas canvas)
            canvas.ClearPreview(child);
        child.ClearValue(Control.WidthProperty);
        child.ClearValue(Control.HeightProperty);
        Panel.InvalidateMeasure();
    }
}
