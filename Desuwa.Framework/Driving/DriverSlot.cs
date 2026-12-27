using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Driving;

/// <summary>
/// Declarative metadata describing one drivable property slot on an Element, Modifier, Arrangement, or Placement.
/// </summary>
public sealed record DriverSlot(
    string Id,
    string Label,
    DriverValueKind Kind,
    string Unit = "",
    double Min = double.NegativeInfinity,
    double Max = double.PositiveInfinity,
    bool Clamp = true,
    double DisplayScale = 1,
    double MinAmount = -100,
    double MaxAmount = 100,
    double DefaultAmount = 10,
    double SmallChange = 1,
    double LargeChange = 10,
    double DragStep = 0.1,
    string Format = "0.##") {
    /// <summary>Reads the undriven model value in native units, before display scaling.</summary>
    public Func<IDrivable, DriverValue>? ReadBase { get; init; }

    public ResourceConstraint? Constraint { get; init; }

    public static DriverSlot Resource(string id, string label, ResourceConstraint constraint) =>
        new(id, label, DriverValueKind.Resource, Clamp: false) { Constraint = constraint };

    /// <summary>When false, the slot uses its base value and its driver stack has no runtime demand.</summary>
    public Func<IDrivable, bool>? Active { get; init; }

    public static DriverSlot Number(
        string id,
        string label,
        double min = double.NegativeInfinity,
        double max = double.PositiveInfinity,
        string unit = "",
        bool clamp = true,
        double displayScale = 1,
        double? minAmount = null,
        double? maxAmount = null,
        double defaultAmount = 10,
        double smallChange = 1,
        double largeChange = 10,
        double dragStep = 0.1,
        string format = "0.##") {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        double scale = double.IsFinite(displayScale) && displayScale > 0 ? displayScale : 1;
        double span = double.IsFinite(min) && double.IsFinite(max) && max > min ? (max - min) * scale : 1000;
        return new DriverSlot(
            id, label, DriverValueKind.Number, unit, min, max, clamp, scale,
            minAmount ?? -span,
            maxAmount ?? span,
            defaultAmount,
            smallChange, largeChange, dragStep, format);
    }

    public static DriverSlot Vector2(string id, string label, double min = double.NegativeInfinity,
        double max = double.PositiveInfinity, string unit = "", double displayScale = 1,
        double smallChange = 1, string format = "0.##") =>
        Number(id, label, min, max, unit, displayScale: displayScale, smallChange: smallChange, format: format)
            with { Kind = DriverValueKind.Vector2 };

    public static DriverSlot Bool(string id, string label) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return new DriverSlot(id, label, DriverValueKind.Bool, MinAmount: -100, MaxAmount: 100, DefaultAmount: 0.5);
    }

    public static DriverSlot Color(string id, string label) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return new DriverSlot(id, label, DriverValueKind.Color, MinAmount: -10, MaxAmount: 10, DefaultAmount: 1,
            SmallChange: 0.1, LargeChange: 0.5, DragStep: 0.01, Format: "0.##");
    }

    public static DriverSlot String(string id, string label) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return new DriverSlot(id, label, DriverValueKind.String, MinAmount: -100, MaxAmount: 100, DefaultAmount: 0.5);
    }
}
