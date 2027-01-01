using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.Framework.Ponder;

/// <summary>A lesson overlay. Coordinates and gesture positions are DIPs relative to the guide layer.</summary>
public abstract class PonderGuide {
    public static PonderGuide Draw(Action<PonderGuideContext> draw) => new InlineGuide(draw);

    public static PonderGuide Draw(Action<PonderGuideContext> draw, Func<PonderGuideContext, string, Point?> anchor) =>
        new InlineGuide(draw, anchor: anchor ?? throw new ArgumentNullException(nameof(anchor)));

    public static PonderGuide Draw(Action<PonderGuideContext> draw,
        Func<PonderGuideContext, Point, bool> hitTest,
        Func<PonderGuideContext, GizmoPointer, IGizmoGesture> beginGesture,
        Func<PonderGuideContext, string, Point?>? anchor = null) {
        ArgumentNullException.ThrowIfNull(hitTest);
        ArgumentNullException.ThrowIfNull(beginGesture);
        return new InlineGuide(draw, hitTest, beginGesture, anchor);
    }

    public abstract void Render(PonderGuideContext context);

    /// <summary>Return a named location for a scripted pointer, or null if unavailable.</summary>
    public virtual Point? Anchor(PonderGuideContext context, string key) => null;

    /// <summary>Only claim interactive handles. This query must have no side effects.</summary>
    public virtual bool HitTest(PonderGuideContext context, Point position) => false;

    /// <summary>Called on a primary press over a claimed handle. The layer completes or cancels the gesture once.</summary>
    public virtual IGizmoGesture? BeginGesture(PonderGuideContext context, GizmoPointer pointer) => null;

    sealed class InlineGuide(Action<PonderGuideContext> draw,
        Func<PonderGuideContext, Point, bool>? hitTest = null,
        Func<PonderGuideContext, GizmoPointer, IGizmoGesture>? beginGesture = null,
        Func<PonderGuideContext, string, Point?>? anchor = null) : PonderGuide {
        readonly Action<PonderGuideContext> _draw = draw ?? throw new ArgumentNullException(nameof(draw));
        public override void Render(PonderGuideContext context) => _draw(context);
        public override Point? Anchor(PonderGuideContext context, string key) => anchor?.Invoke(context, key);
        public override bool HitTest(PonderGuideContext context, Point position) => hitTest?.Invoke(context, position) == true;
        public override IGizmoGesture? BeginGesture(PonderGuideContext context, GizmoPointer pointer) => beginGesture?.Invoke(context, pointer);
    }
}

public sealed class PonderGuideTheme {
    internal PonderGuideTheme(IBrush accent, IBrush foreground, IBrush background) {
        Accent = accent;
        Foreground = foreground;
        Background = background;
        Stroke = new Pen(accent, 2, lineCap: PenLineCap.Round);
        Rim = new Pen(background, 1.5);
    }

    public IBrush Accent { get; }
    public IBrush Foreground { get; }
    public IBrush Background { get; }
    public IPen Stroke { get; }
    internal IPen Rim { get; }
}

/// <summary>A snapshot for one callback. Use drawing helpers only inside <see cref="PonderGuide.Render"/>.</summary>
public readonly struct PonderGuideContext {
    readonly Func<PonderAnchor, Point?> _resolve;
    readonly DrawingContext? _drawing;

    readonly double _progress;
    readonly double _pointScale;

    internal PonderGuideContext(Func<PonderAnchor, Point?> resolve, double seconds, Size size, PonderGuideTheme theme,
        DrawingContext? drawing, double progress = 1, double pointScale = 1) {
        _progress = progress;
        _pointScale = pointScale;
        _resolve = resolve;
        Seconds = seconds;
        Size = size;
        Theme = theme;
        _drawing = drawing;
    }

    public double Seconds { get; }
    public Size Size { get; }
    public PonderGuideTheme Theme { get; }
    public DrawingContext Drawing => _drawing ?? throw new InvalidOperationException("Drawing is only available during guide rendering.");
    public Point? Resolve(PonderAnchor anchor) => _resolve(anchor);

    Point Tip(Point from, Point to) => _progress == 1 ? to : from + (Vector)(to - from) * _progress;

    public void Line(Point from, Point to, IPen? pen = null) {
        if (_progress > 0)
            Drawing.DrawLine(pen ?? Theme.Stroke, from, Tip(from, to));
    }

    public void Arrow(Point from, Point to, IPen? pen = null, double headSize = 9) {
        to = Tip(from, to);
        var delta = (Vector)(to - from);
        double length = delta.Length;
        if (length == 0)
            return;
        var head = delta * (Math.Min(headSize, length) / length);
        var side = new Vector(-head.Y, head.X) * 0.5;
        pen ??= Theme.Stroke;
        Drawing.DrawLine(pen, from, to);
        Drawing.DrawLine(pen, to, to - head + side);
        Drawing.DrawLine(pen, to, to - head - side);
    }

    /// <summary>Zero degrees points right. Positive sweeps run clockwise, up to one full turn.</summary>
    public void AngleArc(Point center, double radius, double startDegrees, double sweepDegrees, IPen? pen = null) {
        if (radius <= 0 || sweepDegrees == 0)
            return;
        if (Math.Abs(sweepDegrees) >= 360) {
            Drawing.DrawEllipse(null, pen ?? Theme.Stroke, center, radius, radius);
            return;
        }
        Point At(double degrees) {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            return new Point(center.X + cos * radius, center.Y + sin * radius);
        }
        var arc = new StreamGeometry();
        using (var path = arc.Open()) {
            path.BeginFigure(At(startDegrees), false);
            path.ArcTo(At(startDegrees + sweepDegrees), new Size(radius, radius), 0, Math.Abs(sweepDegrees) > 180,
                sweepDegrees > 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
            path.EndFigure(false);
        }
        Drawing.DrawGeometry(null, pen ?? Theme.Stroke, arc);
    }

    public void Outline(Rect bounds, IPen? pen = null, double cornerRadius = 4) =>
        Drawing.DrawRectangle(null, pen ?? Theme.Stroke, bounds, cornerRadius, cornerRadius);

    public void Point(Point center, double radius = 5, IBrush? fill = null) {
        radius *= _pointScale;
        Drawing.DrawEllipse(fill ?? Theme.Accent, Theme.Rim, center, radius, radius);
    }

    /// <summary>Draw a centered caption with a contrasting background.</summary>
    public void Label(Point center, string text, double fontSize = 13) {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, fontSize, Theme.Foreground);
        var origin = new Point(center.X - label.Width / 2, center.Y - label.Height / 2);
        Drawing.DrawRectangle(Theme.Background, null, new Rect(origin.X - 6, origin.Y - 3, label.Width + 12, label.Height + 6), 4, 4);
        Drawing.DrawText(label, origin);
    }
}
