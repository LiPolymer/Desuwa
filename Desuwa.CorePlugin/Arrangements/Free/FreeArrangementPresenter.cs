using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreeArrangementPresenter(FreeArrangement arrangement)
    : ArrangementPresenter<FreeArrangement, FreePlacement>(arrangement) {
    public override Panel Panel { get; } = new FreeCanvas(arrangement);

    protected override void ApplyPlacement(ElementHost child, FreePlacement placement) {
        Panel.InvalidateMeasure();
        placement.Slot.Apply(child);
    }

    protected override void ClearPlacement(ElementHost child) {
        Panel.InvalidateMeasure();
        child.ClearValue(Canvas.LeftProperty);
        child.ClearValue(Canvas.TopProperty);
        child.ClearValue(Control.WidthProperty);
        child.ClearValue(Control.HeightProperty);
    }
}
