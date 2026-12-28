namespace Desuwa.Framework.Plugins;

/// <summary>Semantic property kind used by the <c>[ModelProperty]</c> source generator.</summary>
public enum PropertyKind {
    Auto = 0,
    Number,
    Integer,
    Ratio,
    Length,
    Angle,
    Duration,
    Boolean,
    Text,
    Color,
    Vector2,
    RelativePoint,
    Point,
    Enum
}

/// <summary>
/// Declares a model property whose partial getter/setter, <c>&lt;Name&gt;Field</c> descriptor,
/// change notifications, and automatic schema registration are generated at compile time.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public sealed class ModelPropertyAttribute : Attribute {
    public ModelPropertyAttribute(string id, string label, PropertyKind kind = PropertyKind.Auto) {
        Id = id;
        Label = label;
        Kind = kind;
    }

    public ModelPropertyAttribute(string label, PropertyKind kind = PropertyKind.Auto) {
        Label = label;
        Kind = kind;
    }

    public ModelPropertyAttribute(PropertyKind kind = PropertyKind.Auto) {
        Kind = kind;
    }

    public string? Id { get; init; }
    public string? Label { get; init; }
    public PropertyKind Kind { get; init; }

    public object? Default { get; init; }
    public object? EnabledDefault { get; init; }
    public string? Type { get; init; }
    public string? Slot { get; init; }

    public bool Drivable { get; init; }
    public bool Transient { get; init; }
    public bool ShowInInspector { get; init; } = true;
    public bool Advanced { get; init; }
    public bool Exposable { get; init; } = true;
    public bool UseSlotUnits { get; init; }
    public string? UseSlotUnitsWhen { get; init; }

    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    public bool Clamp { get; init; } = true;

    public double Step { get; init; } = double.NaN;
    public double LargeStep { get; init; } = double.NaN;
    public double DragStep { get; init; } = double.NaN;
    public double DisplayScale { get; init; } = double.NaN;

    public double MinAmount { get; init; } = double.NaN;
    public double MaxAmount { get; init; } = double.NaN;
    public double DefaultAmount { get; init; } = double.NaN;

    public string? Unit { get; init; }
    public string? Format { get; init; }
    public bool RatioLock { get; init; }

    public bool Multiline { get; init; }
    public bool Monospace { get; init; }
    public bool NonEmpty { get; init; }
    public string? Placeholder { get; init; }

    public string? Visible { get; init; }
    public string? Active { get; init; }
    public string? Persist { get; init; }
    public string? When { get; init; }
    public string[]? NotifyAlso { get; init; }
}
