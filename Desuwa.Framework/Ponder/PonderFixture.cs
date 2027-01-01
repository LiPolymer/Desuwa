using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Ponder;

public enum PonderDock { Left, Right, TopLeft, TopRight, BottomLeft, BottomRight, Center }

/// <summary>Per-mount services and cancellation for lesson-local controls. A seek creates a fresh mount.</summary>
public sealed record PonderFixtureContext(IServiceProvider Services, CancellationToken Lifetime);

/// <summary>A stage-local tool or custom control. Keep this handle in the lesson builder, never in a scene model.</summary>
public sealed class PonderFixture {
    internal PonderFixture(string title, Size size, IDrivable? target, string? fieldId,
        Func<PonderFixtureContext, Control>? factory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!double.IsFinite(size.Width) || size.Width <= 0 || !double.IsFinite(size.Height) || size.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        Title = title;
        Size = size;
        Target = target;
        FieldId = fieldId;
        Factory = factory;
    }
    public string Title { get; }
    public Size Size { get; }
    internal IDrivable? Target { get; }
    internal string? FieldId { get; }
    internal PonderFixture? Parent { get; init; }
    internal Func<PonderFixtureContext, Control>? Factory { get; }
}

/// <summary>Positions are fractions of the target. Re-resolved after layout and on every animated frame.</summary>
public abstract record PonderAnchor {
    private PonderAnchor() { }
    internal sealed record StagePoint(Point Position) : PonderAnchor;
    internal sealed record ElementPoint(Element Target, Point Position) : PonderAnchor;
    internal sealed record ToolPoint(PonderFixture Fixture, string? Key, Point Position) : PonderAnchor;
    internal sealed record GuidePoint(PonderGuide GuideTarget, string Key) : PonderAnchor;

    public static PonderAnchor Stage(double x, double y) => new StagePoint(PositionOf(x, y));
    public static PonderAnchor Element(Element element, double x = .5, double y = .5) =>
        new ElementPoint(element ?? throw new ArgumentNullException(nameof(element)), PositionOf(x, y));
    public static PonderAnchor Tool(PonderFixture fixture, string? key = null, double x = .5, double y = .5) =>
        new ToolPoint(fixture ?? throw new ArgumentNullException(nameof(fixture)), key, PositionOf(x, y));
    public static PonderAnchor Guide(PonderGuide guide, string key) =>
        new GuidePoint(guide ?? throw new ArgumentNullException(nameof(guide)), key);

    static Point PositionOf(double x, double y) => double.IsFinite(x) && double.IsFinite(y)
        ? new Point(x, y) : throw new ArgumentException("Anchor coordinates must be finite.");
}
