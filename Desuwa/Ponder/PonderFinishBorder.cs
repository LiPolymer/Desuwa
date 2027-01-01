using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desuwa.Ponder;

internal sealed class PonderFinishBorder : Control {
    const double Duration = 1.6;
    static readonly StyledProperty<IBrush?> SuccessProperty =
        AvaloniaProperty.Register<PonderFinishBorder, IBrush?>("Success");

    readonly LinearGradientBrush _sweep = new();
    readonly RadialGradientBrush _corner = new() {
        Center = RelativePoint.TopLeft,
        GradientOrigin = RelativePoint.TopLeft,
        RadiusX = new RelativeScalar(1, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(1, RelativeUnit.Relative)
    };
    readonly Pen _edge;
    readonly Pen _bloom;
    readonly Pen _halo;
    Color? _color;
    double _seconds = Duration;

    static PonderFinishBorder() => AffectsRender<PonderFinishBorder>(SuccessProperty);

    public PonderFinishBorder() {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Bind(SuccessProperty, this.GetResourceObservable("SystemFillColorSuccessBrush"));
        _edge = new Pen(_sweep, 2);
        _bloom = new Pen(_sweep, 7);
        _halo = new Pen(_sweep, 16);
    }

    internal void Sample(double elapsedSeconds) {
        double seconds = Math.Clamp(elapsedSeconds, 0, Duration);
        if (_seconds == seconds)
            return;
        _seconds = seconds;
        InvalidateVisual();
    }

    void SetColor(Color color) {
        if (_color == color)
            return;
        _color = color;
        Color Tint(byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
        // The trailing stop remains on screen after the bright crest passes.
        _sweep.GradientStops = [new(Tint(160), 0), new(Tint(192), 0.42), new(color, 0.74), new(Tint(0), 1)];
        _corner.GradientStops = [new(color, 0), new(Tint(114), 0.23), new(Tint(30), 0.58), new(Tint(0), 1)];
    }

    public override void Render(DrawingContext context) {
        double width = Bounds.Width, height = Bounds.Height;
        if (_seconds >= Duration || width <= 2 || height <= 2 || GetValue(SuccessProperty) is not ISolidColorBrush brush)
            return;
        SetColor(brush.Color);

        // Project the whole stage onto a shallow diagonal so the sweep also travels along the sides.
        const double slope = 0.32;
        double span = (width + slope * height) / (1 + slope * slope);
        double band = span * 0.36;
        double front = (span + band) * Math.Min(1, _seconds / 0.4);
        _sweep.StartPoint = new RelativePoint(front - band, (front - band) * slope, RelativeUnit.Absolute);
        _sweep.EndPoint = new RelativePoint(front, front * slope, RelativeUnit.Absolute);

        double fade = 1 - Smooth(_seconds - 0.6);
        var frame = new Rect(1, 1, width - 2, height - 2);
        using (context.PushOpacity(0.07 * fade))
            context.DrawRectangle(null, _halo, frame, 6, 6);
        using (context.PushOpacity(0.18 * fade))
            context.DrawRectangle(null, _bloom, frame, 6, 6);
        using (context.PushOpacity(fade))
            context.DrawRectangle(null, _edge, frame, 6, 6);

        double peak = Smooth((_seconds - 0.08) / 0.2);
        if (peak == 0)
            return;
        double radius = Math.Min(84, Math.Min(width, height) / 2);
        var patch = new Rect(0, 0, radius, radius);
        using var clip = context.PushClip(new RoundedRect(new Rect(Bounds.Size), 7));
        using var glow = context.PushOpacity(0.52 * peak * fade);
        context.DrawRectangle(_corner, null, patch);
        using (context.PushTransform(new Matrix(-1, 0, 0, 1, width, 0)))
            context.DrawRectangle(_corner, null, patch);
        using (context.PushTransform(new Matrix(1, 0, 0, -1, 0, height)))
            context.DrawRectangle(_corner, null, patch);
        using (context.PushTransform(new Matrix(-1, 0, 0, -1, width, height)))
            context.DrawRectangle(_corner, null, patch);
    }

    static double Smooth(double value) {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
