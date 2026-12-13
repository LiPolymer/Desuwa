using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreeArrangementPresenter(FreeArrangement arrangement)
    : ArrangementPresenter<FreeArrangement, FreePlacement>(arrangement) {
    public override Panel Panel { get; } = new FreeCanvas(arrangement);

    protected override void ApplyPlacement(ElementHost child, FreePlacement placement) {
        Panel.InvalidateMeasure();
        Canvas.SetLeft(child, placement.X);
        Canvas.SetTop(child, placement.Y);
    }

    protected override void ClearPlacement(ElementHost child) {
        Panel.InvalidateMeasure();
        child.ClearValue(Canvas.LeftProperty);
        child.ClearValue(Canvas.TopProperty);
    }
}
