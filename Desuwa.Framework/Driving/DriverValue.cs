using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Driving;

public enum DriverValueKind {
    Number,
    Bool,
    Color,
    String,
    Vector2,
    Resource
}

/// <summary>
/// Lean hot-path discriminated value carried through the driver and variable pipeline.
/// Carries immutable references, never mutable playback or decoder state.
/// </summary>
public readonly record struct DriverValue {
    readonly double _number;
    readonly double _y;
    readonly Color _color;
    readonly object? _payload;
    public ResourceConstraint? Constraint { get; }

    public DriverValueKind Kind { get; }

    DriverValue(DriverValueKind kind, double number = 0, double y = 0, Color color = default, object? payload = null,
        ResourceConstraint? constraint = null) {
        Kind = kind;
        _number = number;
        _y = y;
        _color = color;
        _payload = payload;
        Constraint = constraint;
    }

    public static DriverValue Zero { get; } = FromNumber(0);
    public static DriverValue False { get; } = FromBool(false);
    public static DriverValue True { get; } = FromBool(true);
    public static DriverValue White { get; } = FromColor(Colors.White);
    public static DriverValue Empty { get; } = FromString(string.Empty);

    public static DriverValue FromNumber(double value) =>
        new(DriverValueKind.Number, number: double.IsFinite(value) ? value : 0);

    public static DriverValue FromBool(bool value) =>
        new(DriverValueKind.Bool, number: value ? 1 : 0);

    public static DriverValue FromVector(Vector value) =>
        new(DriverValueKind.Vector2, double.IsFinite(value.X) ? value.X : 0, double.IsFinite(value.Y) ? value.Y : 0);

    public Vector AsVector(Vector fallback = default) =>
        Kind == DriverValueKind.Vector2 ? new Vector(_number, _y) : fallback;

    public DriverValue Clamp(double min, double max) => Kind switch {
        DriverValueKind.Number => FromNumber(Math.Clamp(_number, min, max)),
        DriverValueKind.Vector2 => FromVector(new(Math.Clamp(_number, min, max), Math.Clamp(_y, min, max))),
        _ => this
    };

    public static DriverValue FromColor(Color value) =>
        new(DriverValueKind.Color, color: value);

    public static DriverValue FromString(string? value) =>
        new(DriverValueKind.String, payload: value ?? string.Empty);

    public static DriverValue FromResource(ResourceConstraint constraint, ResourceReference? reference) {
        ArgumentNullException.ThrowIfNull(constraint);
        return new(DriverValueKind.Resource, payload: reference, constraint: constraint);
    }

    public ResourceReference? AsResource() => _payload as ResourceReference;

    public bool SameType(DriverValue other) => Kind == other.Kind && Constraint == other.Constraint;

    public static DriverValue DefaultFor(DriverValueKind kind) => kind switch {
        DriverValueKind.Vector2 => FromVector(default),
        DriverValueKind.Bool => False,
        DriverValueKind.Color => White,
        DriverValueKind.String => Empty,
        DriverValueKind.Resource => new(DriverValueKind.Resource),
        _ => Zero
    };

    public double AsNumber(double fallback = 0) => Kind switch {
        DriverValueKind.Number or DriverValueKind.Bool => _number,
        _ => fallback
    };

    public bool TryAsNumber(out double value) {
        switch (Kind) {
            case DriverValueKind.Number:
            case DriverValueKind.Bool:
                value = _number;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public bool AsBool(bool fallback = false) => Kind switch {
        DriverValueKind.Bool or DriverValueKind.Number => _number >= 0.5,
        _ => fallback
    };

    public Color AsColor(Color fallback = default) =>
        Kind == DriverValueKind.Color ? _color : fallback;

    public string AsString(string fallback = "") => Kind switch {
        DriverValueKind.String => (string?)_payload ?? string.Empty,
        DriverValueKind.Resource => _payload switch {
            PublishedResourceReference published => published.Name,
            FileReference.External external => Path.GetFileName(external.Path),
            FileReference.Managed => "素材库资源",
            ResourceCollection.Folder folder => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path)),
            ResourceCollection.Snapshot snapshot => $"集合 · {snapshot.Items.Length} 项",
            ResourceCollection.Query => "素材分组",
            ResourceCollection.Named => "素材集合",
            _ => "未选择"
        },
        DriverValueKind.Number => _number.ToString("0.##", CultureInfo.InvariantCulture),
        DriverValueKind.Bool => AsBool() ? "true" : "false",
        DriverValueKind.Vector2 => FormatVector(),
        DriverValueKind.Color => FormatColor(_color),
        _ => fallback
    };

    public string FormatVector(double scale = 1, string format = "0.##") =>
        $"({(_number * scale).ToString(format, CultureInfo.InvariantCulture)}, {(_y * scale).ToString(format, CultureInfo.InvariantCulture)})";

    public static string FormatColor(Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    public override string ToString() => AsString();
}
