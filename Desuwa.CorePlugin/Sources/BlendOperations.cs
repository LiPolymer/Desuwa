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
    static readonly DriverParameter NumberMode = new("mode", "混合模式", FromString(Replace.Id), Choices: [
        Replace, new("add", "叠加 (+)"), new("subtract", "相减 (−)"), new("multiply", "相乘 (×)"),
        new("divide", "相除 (÷)"), new("relativeMultiply", "相对增幅"), new("min", "最小值"), new("max", "最大值")
    ]);
    static readonly DriverParameter BoolMode = new("mode", "混合模式", FromString(Replace.Id), Choices: [
        Replace, new("invert", "取反"), new("and", "与"), new("or", "或"), new("xor", "异或")
    ]);
    static readonly DriverParameter ColorMode = new("mode", "混合模式", FromString(Replace.Id), Choices: [
        Replace, new("multiply", "正片叠底"), new("screen", "滤色"), new("overlay", "叠加"),
        new("darken", "变暗"), new("lighten", "变亮")
    ]);
    static readonly DriverParameter StringMode = new("mode", "混合模式", FromString(Replace.Id), Choices: [
        Replace, new("prepend", "前置"), new("append", "追加")
    ]);
    static readonly DriverParameter Amount = new("amount", "幅度", FromNumber(1),
        Visible: static d => d.Parameter(NumberMode).AsString() switch {
            "relativeMultiply" => true,
            "add" or "subtract" => d.Stack(Content) is not [{ SourceId: "desuwa.core:value-number" }] ||
                d.Parameters.TryGetValue("amount", out var amount) && amount.AsNumber() != 1,
            _ => false
        },
        UseSlotUnits: static d => d.Parameter(NumberMode).AsString() is "add" or "subtract",
        IsOffset: static d => d.Parameter(NumberMode).AsString() == "add");
    static readonly DriverParameter Mix = new("mix", "混合强度 (%)", FromNumber(1), 0, 1, .01, DisplayScale: 100);

    internal static void Register(PluginBuilder builder, Kind kind, string suffix) {
        var mode = kind switch {
            Kind.Number => NumberMode,
            Kind.Bool => BoolMode,
            Kind.Color => ColorMode,
            Kind.String => StringMode,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        bool CanUnwrap(ValueDriver d) => d.Enabled && d.Stacks.Count == 1 && d.Stack(Content).Count > 0 &&
            d.Parameter(mode).AsString() == Replace.Id && d.Parameter(Mix).AsNumber() == 1;

        builder.DriverSource(new("desuwa.core:blend-" + suffix, "混合", DriverSourceScope.Surface, kind, PresentationActivity.OnChange,
            InputKind: kind, Parameters: kind == Kind.Number ? [mode, Amount, Mix] : [mode, Mix],
            Icon: "Layer", Category: "容器", Bypass: d => Bypass(d, kind),
            Stacks: [new(Content, "内容", kind, kind, InlineSingleChild: true, AllowRangeWrapping: true, CanUnwrap: CanUnwrap,
                AlwaysEvaluate: true, InlineSlotUnits: static d => d.Parameter(NumberMode).AsString() is not ("multiply" or "divide" or "relativeMultiply"))],
            InitializeInline: kind == Kind.Number ? InitializeNumber : null), _ => new Blend(mode));
    }

    static bool Bypass(ValueDriver d, Kind kind) {
        double strength = d.Parameter(Mix).AsNumber();
        return strength == 0 || strength < .5 && kind is Kind.Bool or Kind.String ||
            !d.Stack(Content).Exists(static child => child.Enabled);
    }

    static ValueDriver InitializeNumber(DriverSlot slot, ValueDriver d) {
        var child = d.Stack(Content)[0];
        double amount = child.SourceId == "desuwa.core:value-number" || child.VariableId != null ? 1 : slot.DefaultAmount;
        return d with { Parameters = d.Parameters.SetItem(NumberMode.Id, FromString("add")).SetItem(Amount.Id, FromNumber(amount)) };
    }

    sealed class Blend(DriverParameter modeParameter) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var input = context.Input;
            var content = context.EvaluateStack(Content, input);
            var mode = context.Operation.Parameter(modeParameter).AsString();
            double mix = context.Operation.Parameter(Mix).AsNumber();
            var result = mode == Replace.Id ? content : input.Kind switch {
                Kind.Number => BlendNumber(context, mode, content.AsNumber()),
                Kind.Color => FromColor(BlendColor(mode, input.AsColor(), content.AsColor())),
                Kind.Bool => FromBool(BlendBool(mode, input.AsBool(), content.AsBool())),
                Kind.String => BlendString(context, mode, content.AsString()),
                _ => input
            };
            if (mix == 1)
                return result;
            return input.Kind switch {
                Kind.Number => FromNumber(input.AsNumber() * (1 - mix) + result.AsNumber() * mix),
                Kind.Color => FromColor(ConversionOperations.Interpolate(input.AsColor(), result.AsColor(), mix)),
                _ => result
            };
        }

        public void Dispose() { }
    }

    static DriverValue BlendNumber(in DriverSampleContext context, string mode, double y) {
        double x = context.Input.AsNumber();
        if (mode == "divide" && y == 0) {
            context.Warn("除数为零，已跳过");
            return context.Input;
        }
        double result = mode switch {
            "add" => x + y * context.Operation.Parameter(Amount).AsNumber(),
            "subtract" => x - y * context.Operation.Parameter(Amount).AsNumber(),
            "multiply" => x * y,
            "divide" => x / y,
            "relativeMultiply" => x * (1 + y * context.Operation.Parameter(Amount).AsNumber()),
            "min" => Math.Min(x, y),
            "max" => Math.Max(x, y),
            _ => x
        };
        if (double.IsFinite(result))
            return FromNumber(result);
        context.Warn("计算结果溢出，已跳过");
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
