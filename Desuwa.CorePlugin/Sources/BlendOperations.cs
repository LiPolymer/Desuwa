using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;
using static Desuwa.Framework.Driving.DriverValue;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

public abstract partial class OperandDriver : Driver {
    [ObservableProperty] public partial string Mode { get; set; } = "override";
}

public sealed partial class BlendDriver<T> : OperandDriver {
    [ObservableProperty] public partial double Amount { get; set; } = 1;
    [ObservableProperty] public partial double Mix { get; set; } = 1;
    public DriverStack Content { get; } = new();
}

internal static class BlendOperations {
    const string Content = "content";
    static readonly FieldChoice Replace = new("override", "覆盖 (=)");
    static readonly ModelField<string> NumberMode = new("mode", "运算", Properties.Text.WithChoices([
        Replace, new("add", "叠加 (+)"), new("subtract", "相减 (−)"), new("multiply", "相乘 (×)"),
        new("divide", "相除 (÷)"), new("relativeMultiply", "相对增幅"), new("min", "最小值"), new("max", "最大值")
    ]), Replace.Id);
    static readonly ModelField<string> BoolMode = new("mode", "运算", Properties.Text.WithChoices([
        Replace, new("invert", "取反"), new("and", "与"), new("or", "或"), new("xor", "异或")
    ]), Replace.Id);
    static readonly ModelField<string> ColorMode = new("mode", "运算", Properties.Text.WithChoices([
        Replace, new("multiply", "正片叠底"), new("screen", "滤色"), new("overlay", "叠加"),
        new("darken", "变暗"), new("lighten", "变亮")
    ]), Replace.Id);
    static readonly ModelField<string> StringMode = new("mode", "运算", Properties.Text.WithChoices([
        Replace, new("prepend", "前置"), new("append", "追加")
    ]), Replace.Id);
    static readonly ModelField<double> Amount = new("amount", "幅度", Properties.Number, 1,
        visible: UsesAmount, useSlotUnits: static d => ((OperandDriver)d).Mode is "add" or "subtract",
        drivable: true, active: UsesAmount);
    static readonly ModelField<double> Mix = new("mix", "混合强度 (%)", Properties.Ratio, 1, drivable: true);

    static bool UsesAmount(IDrivable driver) => UsesAmount(((OperandDriver)driver).Mode);
    static bool UsesAmount(string mode) => mode is "add" or "subtract" or "relativeMultiply";

    internal static ModelField<string> ModeFor(Kind kind) => kind switch {
        Kind.Number or Kind.Vector2 => NumberMode,
        Kind.Bool => BoolMode,
        Kind.Color => ColorMode,
        Kind.String => StringMode,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static void Register<T>(PluginBuilder builder, Kind kind, string suffix) {
        var mode = ModeFor(kind);
        static bool CanUnwrap(Driver d) => d is BlendDriver<T> blend && blend.IsEnabled &&
            blend.Drivers.Count == 0 && blend.Content.Operations.Count > 0 &&
            blend.Mode == Replace.Id && blend.Mix == 1;

        var registration = builder.Driver<BlendDriver<T>>("blend-" + suffix)
            .Catalog("合成", "容器", static () => new FluentIcon { Icon = FluentGlyph.Layer, FontSize = 14 }).Input(kind).Output(kind).Activity(PresentationActivity.OnChange)
            .Field(mode, static d => d.Mode, static (d, v) => d.Mode = v);
        if (kind is Kind.Number or Kind.Vector2)
            registration.Field(Amount, static d => d.Amount, static (d, v) => d.Amount = v);
        registration.Field(Mix, static d => d.Mix, static (d, v) => d.Mix = v)
            .Summary(d => $"{ModeSymbol(mode, d.Mode, kind)} · {d.Mix:0%}")
            .Bypass(static d => !d.Content.Operations.Exists(static child => child.IsEnabled))
            .Stack(new(Content, "内容", kind, kind, AllowRangeWrapping: true, CanUnwrap: CanUnwrap), static d => d.Content)
            .Runtime((_, _) => new Blend(mode));
    }

    sealed class Blend(ModelField<string> modeField) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var input = context.Input;
            double mix = context.Parameter(Mix);
            if (mix == 0 || mix < .5 && input.Kind is Kind.Bool or Kind.String)
                return input;
            var mode = context.Parameter(modeField);
            double amount = UsesAmount(mode) ? context.Parameter(Amount) : 1;
            var result = Apply(context, mode, context.EvaluateStack(Content, input), amount);
            if (mix == 1)
                return result;
            return input.Kind switch {
                Kind.Number => FromNumber(input.AsNumber() * (1 - mix) + result.AsNumber() * mix),
                Kind.Vector2 => FromVector(input.AsVector() * (1 - mix) + result.AsVector() * mix),
                Kind.Color => FromColor(ConversionOperations.Interpolate(input.AsColor(), result.AsColor(), mix)),
                _ => result
            };
        }

        public void Dispose() { }
    }

    static string ModeLabel(ModelField<string> mode, string id) {
        foreach (var choice in mode.Choices)
            if (choice.Id == id) return choice.Label;
        return id;
    }

    static string ModeSymbol(ModelField<string> mode, string id, Kind kind) {
        if (id == Replace.Id) return "=";
        if (kind == Kind.Color) return ModeLabel(mode, id);
        return id switch {
            "add" => "+",
            "subtract" => "−",
            "multiply" => "×",
            "divide" => "÷",
            "relativeMultiply" => "×+",
            "min" => "min",
            "max" => "max",
            "invert" => "!",
            "and" => "&",
            "or" => "|",
            "xor" => "^",
            "prepend" => "←",
            "append" => "→",
            _ => ModeLabel(mode, id)
        };
    }

    internal static string FormatOperand(ModelField<string> mode, string id, DriverValue value) {
        if (id == Replace.Id) return $"={value}";
        if (value.Kind == Kind.Color) return $"{ModeLabel(mode, id)} {value}";
        return id switch {
            "add" => $"+{value}",
            "subtract" => $"−{value}",
            "multiply" => $"×{value}",
            "divide" => $"÷{value}",
            "relativeMultiply" => $"×(1+{value})",
            "min" => $"min {value}",
            "max" => $"max {value}",
            "invert" => $"!{value}",
            "and" => $"& {value}",
            "or" => $"| {value}",
            "xor" => $"^ {value}",
            "prepend" => $"←{value}",
            "append" => $"→{value}",
            _ => $"{ModeLabel(mode, id)} {value}"
        };
    }

    internal static DriverValue Apply(in DriverSampleContext context, string mode, DriverValue operand, double amount = 1) {
        if (mode == Replace.Id) return operand;
        var input = context.Input;
        return input.Kind switch {
            Kind.Number or Kind.Vector2 => BlendNumeric(context, mode, operand, amount),
            Kind.Color => FromColor(BlendColor(mode, input.AsColor(), operand.AsColor())),
            Kind.Bool => FromBool(BlendBool(mode, input.AsBool(), operand.AsBool())),
            Kind.String => BlendString(context, mode, operand.AsString()),
            _ => input
        };
    }

    static DriverValue BlendNumeric(in DriverSampleContext context, string mode, DriverValue operand, double amount) {
        double Compute(double x, double y) => mode switch {
            "add" => x + y * amount,
            "subtract" => x - y * amount,
            "multiply" => x * y,
            "divide" => x / y,
            "relativeMultiply" => x * (1 + y * amount),
            "min" => Math.Min(x, y),
            "max" => Math.Max(x, y),
            _ => x
        };
        bool divideByZero;
        if (operand.Kind == Kind.Vector2) {
            var a = context.Input.AsVector();
            var b = operand.AsVector();
            divideByZero = mode == "divide" && (b.X == 0 || b.Y == 0);
            if (!divideByZero) {
                double x = Compute(a.X, b.X), y = Compute(a.Y, b.Y);
                if (double.IsFinite(x) && double.IsFinite(y)) return FromVector(new(x, y));
            }
        } else {
            double b = operand.AsNumber();
            divideByZero = mode == "divide" && b == 0;
            if (!divideByZero) {
                double result = Compute(context.Input.AsNumber(), b);
                if (double.IsFinite(result)) return FromNumber(result);
            }
        }
        context.Warn(divideByZero ? "除数为零，已跳过" : "计算结果溢出，已跳过");
        return context.Input;
    }

    static bool BlendBool(string mode, bool x, bool y) => mode switch {
        "and" => x && y,
        "or" => x || y,
        "xor" => x ^ y,
        "invert" => !y,
        _ => y
    };

    static DriverValue BlendString(in DriverSampleContext context, string mode, string y) {
        string x = context.Input.AsString();
        // Repeatedly appending a stack's inherited input can otherwise grow exponentially.
        if (x.Length > 1_048_576 - y.Length) {
            context.Warn("拼接后的文本过长，已跳过");
            return context.Input;
        }
        return FromString(mode == "prepend" ? y + x : x + y);
    }

    static Color BlendColor(string mode, Color x, Color y) {
        // Artistic modes tint the existing color without changing the backdrop's opacity.
        byte Channel(int a, int b) {
            double blended = mode switch {
                "multiply" => a * b / 255d,
                "screen" => 255 - (255 - a) * (255 - b) / 255d,
                "overlay" => a < 128 ? 2 * a * b / 255d : 255 - 2 * (255 - a) * (255 - b) / 255d,
                "darken" => Math.Min(a, b),
                "lighten" => Math.Max(a, b),
                _ => b
            };
            return (byte)Math.Round(a + (blended - a) * y.A / 255);
        }
        return Color.FromArgb(x.A, Channel(x.R, y.R), Channel(x.G, y.G), Channel(x.B, y.B));
    }
}
