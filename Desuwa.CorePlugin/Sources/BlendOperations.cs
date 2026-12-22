using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using static Desuwa.Framework.Driving.DriverValue;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

internal static class BlendOperations {
    const string Content = "content";
    static readonly DriverChoice Replace = new("override", "覆盖 (=)");
    static readonly DriverParameter NumberMode = new("mode", "运算", FromString(Replace.Id), Choices: [
        Replace, new("add", "叠加 (+)"), new("subtract", "相减 (−)"), new("multiply", "相乘 (×)"),
        new("divide", "相除 (÷)"), new("relativeMultiply", "相对增幅"), new("min", "最小值"), new("max", "最大值")
    ]);
    static readonly DriverParameter BoolMode = new("mode", "运算", FromString(Replace.Id), Choices: [
        Replace, new("invert", "取反"), new("and", "与"), new("or", "或"), new("xor", "异或")
    ]);
    static readonly DriverParameter ColorMode = new("mode", "运算", FromString(Replace.Id), Choices: [
        Replace, new("multiply", "正片叠底"), new("screen", "滤色"), new("overlay", "叠加"),
        new("darken", "变暗"), new("lighten", "变亮")
    ]);
    static readonly DriverParameter StringMode = new("mode", "运算", FromString(Replace.Id), Choices: [
        Replace, new("prepend", "前置"), new("append", "追加")
    ]);
    static readonly DriverParameter Amount = new("amount", "幅度", FromNumber(1),
        Visible: static d => UsesAmount(d.Parameter(NumberMode).AsString()),
        UseSlotUnits: static d => d.Parameter(NumberMode).AsString() is "add" or "subtract", Drivable: true);
    static readonly DriverParameter Mix = new("mix", "混合强度 (%)", FromNumber(1), 0, 1, .01, DisplayScale: 100, Drivable: true);

    static bool UsesAmount(string mode) => mode is "add" or "subtract" or "relativeMultiply";

    internal static DriverParameter ModeFor(Kind kind) => kind switch {
        Kind.Number or Kind.Vector2 => NumberMode,
        Kind.Bool => BoolMode,
        Kind.Color => ColorMode,
        Kind.String => StringMode,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static void Register(PluginBuilder builder, Kind kind, string suffix) {
        var mode = ModeFor(kind);
        bool CanUnwrap(ValueDriver d) => d.Enabled && d.Stacks.Count == 1 && d.Stack(Content).Count > 0 &&
            d.Parameter(mode).AsString() == Replace.Id && d.Parameter(Mix).AsNumber() == 1;

        builder.DriverSource(new("desuwa.core:blend-" + suffix, "合成", DriverSourceScope.Surface, kind, PresentationActivity.OnChange,
            Input: kind, Parameters: kind is Kind.Number or Kind.Vector2 ? [mode, Amount, Mix] : [mode, Mix],
            Summary: d => $"{ModeSymbol(mode, d, kind)} · {d.Parameter(Mix).AsNumber():0%}",
            Icon: "Layer", Category: "容器", Bypass: static d => !d.Stack(Content).Exists(static child => child.Enabled),
            Stacks: [new(Content, "内容", kind, kind, AllowRangeWrapping: true, CanUnwrap: CanUnwrap)]), _ => new Blend(mode));
    }

    sealed class Blend(DriverParameter modeParameter) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var input = context.Input;
            double mix = context.Parameter(Mix).AsNumber();
            if (mix == 0 || mix < .5 && input.Kind is Kind.Bool or Kind.String)
                return input;
            var mode = context.Parameter(modeParameter).AsString();
            double amount = UsesAmount(mode) ? context.Parameter(Amount).AsNumber() : 1;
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

    internal static string ModeLabel(DriverParameter mode, ValueDriver driver) {
        var id = driver.Parameter(mode).AsString();
        foreach (var choice in mode.Choices)
            if (choice.Id == id) return choice.Label;
        return id;
    }

    internal static string ModeSymbol(DriverParameter mode, ValueDriver driver, Kind kind) {
        var id = driver.Parameter(mode).AsString();
        if (id == Replace.Id) return "=";
        if (kind == Kind.Color) return ModeLabel(mode, driver);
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
            _ => ModeLabel(mode, driver)
        };
    }

    internal static string FormatOperand(DriverParameter mode, ValueDriver driver, DriverValue value) {
        var id = driver.Parameter(mode).AsString();
        if (id == Replace.Id) return $"={value}";
        if (value.Kind == Kind.Color) return $"{ModeLabel(mode, driver)} {value}";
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
            _ => $"{ModeLabel(mode, driver)} {value}"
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
