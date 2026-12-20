using System.Globalization;
using Avalonia.Media;

namespace Desuwa.Framework.Driving;

public enum DriverValueKind {
    Number,
    Bool,
    Color,
    String
}

/// <summary>
/// Discriminated typed value carried through the driver and variable pipeline.
/// Avoids boxing for Number, Bool, and Color.
/// </summary>
public readonly record struct DriverValue {
    readonly double _number;
    readonly bool _bool;
    readonly Color _color;
    readonly string? _string;

    public DriverValueKind Kind { get; }

    DriverValue(DriverValueKind kind, double number = 0, bool flag = false, Color color = default, string? text = null) {
        Kind = kind;
        _number = number;
        _bool = flag;
        _color = color;
        _string = text;
    }

    public static DriverValue Zero { get; } = FromNumber(0);
    public static DriverValue False { get; } = FromBool(false);
    public static DriverValue True { get; } = FromBool(true);
    public static DriverValue White { get; } = FromColor(Colors.White);
    public static DriverValue Empty { get; } = FromString(string.Empty);

    public static DriverValue FromNumber(double value) =>
        new(DriverValueKind.Number, number: double.IsFinite(value) ? value : 0);

    public static DriverValue FromBool(bool value) =>
        new(DriverValueKind.Bool, flag: value);

    public static DriverValue FromColor(Color value) =>
        new(DriverValueKind.Color, color: value);

    public static DriverValue FromString(string? value) =>
        new(DriverValueKind.String, text: value ?? string.Empty);

    public static DriverValue DefaultFor(DriverValueKind kind) => kind switch {
        DriverValueKind.Bool => False,
        DriverValueKind.Color => White,
        DriverValueKind.String => Empty,
        _ => Zero
    };

    public double AsNumber(double fallback = 0) => Kind switch {
        DriverValueKind.Number => _number,
        DriverValueKind.Bool => _bool ? 1 : 0,
        _ => fallback
    };

    public bool TryAsNumber(out double value) {
        switch (Kind) {
            case DriverValueKind.Number:
                value = _number;
                return true;
            case DriverValueKind.Bool:
                value = _bool ? 1 : 0;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public bool AsBool(bool fallback = false) => Kind switch {
        DriverValueKind.Bool => _bool,
        DriverValueKind.Number => _number >= 0.5,
        _ => fallback
    };

    public Color AsColor(Color fallback = default) =>
        Kind == DriverValueKind.Color ? _color : fallback;

    public string AsString(string fallback = "") => Kind switch {
        DriverValueKind.String => _string ?? string.Empty,
        DriverValueKind.Number => _number.ToString("0.##", CultureInfo.InvariantCulture),
        DriverValueKind.Bool => _bool ? "true" : "false",
        DriverValueKind.Color => FormatColor(_color),
        _ => fallback
    };

    public static string FormatColor(Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    public override string ToString() => AsString();
}
