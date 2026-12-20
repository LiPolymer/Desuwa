using System.Collections.Immutable;
using Avalonia.Media;

namespace Desuwa.Framework.Driving;

public enum DriverCombine {
    Add,
    Multiply,
    Override,
    Threshold,
    Invert,
    Lerp,
    Select
}

/// <summary>
/// Declarative binding from a built-in, plugin, or scene-variable source onto one drivable slot.
/// </summary>
public sealed record ValueDriver(
    string Target,
    string SourceId,
    DriverCombine Combine = DriverCombine.Add,
    double Amount = 0,
    double PeriodSeconds = 4,
    double PhaseOffset = 0,
    double Smoothing = 0.15,
    Guid? VariableId = null,
    Color? ColorValue = null,
    string? TextValue = null) {
    public bool Enabled { get; init; } = true;
}

public interface IDrivable {
    ImmutableList<ValueDriver> Drivers { get; set; }
}

public static class DriverSources {
    public const string Wave = "core:wave";
    public const string Spin = "core:spin";
    public const string PointerX = "core:pointer-x";
    public const string PointerY = "core:pointer-y";
    public const string Hover = "core:hover";
    public const string Variable = "core:variable";
}

public static class DriverMath {
    public const double MinPeriod = 0.1;
    public const double MaxPeriod = 600;
    public const double MaxPhase = 360;
    public const double MaxSmoothing = 5;
    public const double MaxAmount = 100_000;
    public const double SettleEpsilon = 0.0005;

    static readonly DriverCombine[] NumberFromNumber = [DriverCombine.Add, DriverCombine.Multiply, DriverCombine.Override];
    static readonly DriverCombine[] BoolFromBool = [DriverCombine.Override, DriverCombine.Invert];
    static readonly DriverCombine[] BoolFromNumber = [DriverCombine.Threshold, DriverCombine.Invert];
    static readonly DriverCombine[] ColorFromColor = [DriverCombine.Override];
    static readonly DriverCombine[] ColorFromNumber = [DriverCombine.Lerp];
    static readonly DriverCombine[] StringFromString = [DriverCombine.Override];
    static readonly DriverCombine[] StringFromSignal = [DriverCombine.Select];

    public static double DampingAlpha(double dtSeconds, double smoothingSeconds) {
        if (smoothingSeconds <= 0.001)
            return 1;
        if (dtSeconds <= 0)
            return 0;
        return 1 - Math.Exp(-dtSeconds / smoothingSeconds);
    }

    public static Color LerpColor(Color from, Color to, double t) {
        double c = Math.Clamp(double.IsFinite(t) ? t : 0, 0, 1);
        byte LerpByte(byte a, byte b) => (byte)Math.Clamp(Math.Round(a + (b - a) * c), 0, 255);
        return Color.FromArgb(
            LerpByte(from.A, to.A),
            LerpByte(from.R, to.R),
            LerpByte(from.G, to.G),
            LerpByte(from.B, to.B));
    }

    public static IReadOnlyList<DriverCombine> CompatibleCombines(DriverValueKind target, DriverValueKind source) =>
        (target, source) switch {
            (DriverValueKind.Number, DriverValueKind.Number or DriverValueKind.Bool) => NumberFromNumber,
            (DriverValueKind.Bool, DriverValueKind.Bool) => BoolFromBool,
            (DriverValueKind.Bool, DriverValueKind.Number) => BoolFromNumber,
            (DriverValueKind.Color, DriverValueKind.Color) => ColorFromColor,
            (DriverValueKind.Color, DriverValueKind.Number or DriverValueKind.Bool) => ColorFromNumber,
            (DriverValueKind.String, DriverValueKind.String) => StringFromString,
            (DriverValueKind.String, DriverValueKind.Bool or DriverValueKind.Number) => StringFromSignal,
            _ => []
        };

    public static DriverCombine DefaultCombine(DriverValueKind target, DriverValueKind source) {
        var options = CompatibleCombines(target, source);
        return options.Count > 0 ? options[0] : DriverCombine.Override;
    }

    public static double DefaultAmount(DriverCombine combine, DriverSlot slot) => combine switch {
        DriverCombine.Add => slot.DefaultAmount,
        DriverCombine.Multiply => 0.25,
        DriverCombine.Threshold => 0.5,
        DriverCombine.Lerp => 1,
        DriverCombine.Select => 0.5,
        _ => 0
    };

    public static DriverValue Apply(DriverValue current, ValueDriver driver, DriverValue signal) =>
        !driver.Enabled ? current : current.Kind switch {
            DriverValueKind.Number => ApplyNumber(current.AsNumber(), driver, signal),
            DriverValueKind.Bool => ApplyBool(current.AsBool(), driver, signal),
            DriverValueKind.Color => ApplyColor(current.AsColor(), driver, signal),
            DriverValueKind.String => ApplyString(current.AsString(), driver, signal),
            _ => current
        };

    static DriverValue ApplyNumber(double current, ValueDriver driver, DriverValue signal) {
        if (!signal.TryAsNumber(out var s))
            return DriverValue.FromNumber(current);
        return driver.Combine switch {
            DriverCombine.Add => DriverValue.FromNumber(current + s * driver.Amount),
            DriverCombine.Multiply => DriverValue.FromNumber(current * (1 + s * driver.Amount)),
            DriverCombine.Override => DriverValue.FromNumber(s),
            _ => DriverValue.FromNumber(current)
        };
    }

    static DriverValue ApplyBool(bool current, ValueDriver driver, DriverValue signal) => driver.Combine switch {
        DriverCombine.Override => DriverValue.FromBool(signal.AsBool(current)),
        DriverCombine.Invert => DriverValue.FromBool(!signal.AsBool(current)),
        DriverCombine.Threshold => signal.TryAsNumber(out var n)
            ? DriverValue.FromBool(n >= driver.Amount)
            : DriverValue.FromBool(current),
        _ => DriverValue.FromBool(current)
    };

    static DriverValue ApplyColor(Color current, ValueDriver driver, DriverValue signal) => driver.Combine switch {
        DriverCombine.Override => signal.Kind == DriverValueKind.Color ? signal : DriverValue.FromColor(current),
        DriverCombine.Lerp => signal.TryAsNumber(out var n)
            ? DriverValue.FromColor(LerpColor(current, driver.ColorValue ?? Colors.White, n * driver.Amount))
            : DriverValue.FromColor(current),
        _ => DriverValue.FromColor(current)
    };

    static DriverValue ApplyString(string current, ValueDriver driver, DriverValue signal) => driver.Combine switch {
        DriverCombine.Override => signal.Kind == DriverValueKind.String ? signal : DriverValue.FromString(current),
        DriverCombine.Select => (signal.Kind == DriverValueKind.Bool ? signal.AsBool() : signal.AsNumber() >= driver.Amount)
            ? DriverValue.FromString(driver.TextValue ?? string.Empty)
            : DriverValue.FromString(current),
        _ => DriverValue.FromString(current)
    };

    public static string CombineLabel(DriverCombine combine) => combine switch {
        DriverCombine.Add => "叠加 (+)",
        DriverCombine.Multiply => "相乘 (×)",
        DriverCombine.Override => "覆盖 (=)",
        DriverCombine.Threshold => "阈值 (>=)",
        DriverCombine.Invert => "取反 (!)",
        DriverCombine.Lerp => "颜色插值",
        DriverCombine.Select => "条件切换",
        _ => combine.ToString()
    };

    public static string KindLabel(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => "数值",
        DriverValueKind.Bool => "布尔",
        DriverValueKind.Color => "颜色",
        DriverValueKind.String => "文本",
        _ => kind.ToString()
    };

    public static bool IsFiniteInRange(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
