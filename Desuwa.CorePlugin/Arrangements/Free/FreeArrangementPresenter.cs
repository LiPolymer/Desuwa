using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreeArrangementPresenter : ArrangementPresenter<FreeArrangement, FreePlacement> {
    readonly FreeCanvas _canvas;
    public override Panel Panel => _canvas;

    public FreeArrangementPresenter(FreeArrangement arrangement, ElementContext? context = null)
        : base(arrangement, context) {
        _canvas = new FreeCanvas(arrangement) {
            DriverSuspendChanged = (host, suspended) => {
                if (GetPlacementDrivers(host) is { } drivers)
                    drivers.Suspended = suspended;
            }
        };
    }

    protected override void ApplyPlacement(ElementHost child, FreePlacement placement, IDriverValues? drivers) {
        ApplyDimensions(child, placement);
        ApplyDriverOffset(child, drivers);
        Panel.InvalidateMeasure();
        Panel.InvalidateArrange();
    }

    static void ApplyDriverOffset(ElementHost child, IDriverValues? drivers) {
        if (drivers == null || !drivers.HasDrivers || drivers.Suspended) {
            if (child.RenderTransform is TranslateTransform)
                child.RenderTransform = null;
            return;
        }
        double dx = drivers.GetNumber("offsetX", 0);
        double dy = drivers.GetNumber("offsetY", 0);
        if (dx == 0 && dy == 0) {
            if (child.RenderTransform is TranslateTransform)
                child.RenderTransform = null;
            return;
        }
        if (child.RenderTransform is not TranslateTransform translate) {
            translate = new TranslateTransform();
            child.RenderTransform = translate;
        }
        translate.X = dx;
        translate.Y = dy;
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
        _canvas.ClearPreview(child);
        if (child.RenderTransform is TranslateTransform)
            child.RenderTransform = null;
        child.ClearValue(Control.WidthProperty);
        child.ClearValue(Control.HeightProperty);
        Panel.InvalidateMeasure();
    }
}
