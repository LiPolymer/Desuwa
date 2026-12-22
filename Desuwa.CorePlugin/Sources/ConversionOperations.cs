using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using static Desuwa.Framework.Driving.DriverValue;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

internal static class ConversionOperations {
    static readonly DriverParameter Threshold = new("threshold", "阈值 (≥)", FromNumber(.5), Step: .05, Drivable: true);
    static readonly DriverParameter TrueNumber = new("true", "为真时", FromNumber(1), UseSlotUnits: static _ => true, Drivable: true);
    static readonly DriverParameter FalseNumber = new("false", "为假时", Zero, UseSlotUnits: static _ => true, Drivable: true);
    static readonly DriverParameter TrueText = new("true", "为真时", FromString("true"), Drivable: true);
    static readonly DriverParameter FalseText = new("false", "为假时", FromString("false"), Drivable: true);
    static readonly DriverParameter Format = new("format", "格式", FromString("0.##"), Choices: [
        new("0.##", "自动 (最多两位小数)"), new("0", "整数"), new("0.0", "一位小数"),
        new("0.00", "两位小数"), new("0%", "百分比"), new("0.0%", "百分比 (一位小数)")
    ]);
    static readonly DriverParameter Prefix = new("prefix", "前缀", Empty, Drivable: true);
    static readonly DriverParameter Suffix = new("suffix", "后缀", Empty, Drivable: true);
    static readonly DriverParameter Mapping = new("mapping", "映射", FromString("gradient"), Choices: [
        new("gradient", "渐变"), new("grayscale", "灰度")
    ]);
    static readonly DriverParameter Start = new("start", "起点 (0)", FromColor(Colors.Black), Visible: IsGradient, Drivable: true);
    static readonly DriverParameter End = new("end", "终点 (1)", FromColor(Colors.DeepSkyBlue), Visible: IsGradient, Drivable: true);
    static readonly DriverParameter TrueColor = new("true", "为真时", White, Drivable: true);
    static readonly DriverParameter FalseColor = new("false", "为假时", FromColor(Colors.Black), Drivable: true);
    static readonly DriverParameter Channel = new("channel", "通道", FromString("luma"), Choices: [
        new("luma", "亮度"), new("red", "红"), new("green", "绿"), new("blue", "蓝"), new("alpha", "不透明度")
    ]);

    static readonly DriverParameter Axis = new("axis", "分量", FromString("x"), Choices: [
        new("x", "X"), new("y", "Y")
    ]);

    internal static void Register(PluginBuilder builder) {
        void Add(string id, string label, Kind input, Kind output, ConvertValue convert, params ImmutableArray<DriverParameter> parameters) =>
            builder.DriverSource(new("desuwa.core:" + id, label, DriverSourceScope.Surface, output, PresentationActivity.OnChange,
                Input: input, Parameters: parameters, Icon: "ArrowSwap", Category: "转换",
                Summary: _ => $"{DriverMath.KindLabel(input)} → {DriverMath.KindLabel(output)}"), _ => new Converter(convert));

        Add("number-to-vector2", "广播", Kind.Number, Kind.Vector2, static (in DriverSampleContext d) => {
            var n = d.Input.AsNumber();
            return FromVector(new(n, n));
        });
        Add("vector2-component", "提取分量", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(d.Parameter(Axis).AsString() == "x" ? v.X : v.Y);
        }, Axis);
        Add("vector2-length", "长度", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(double.Hypot(v.X, v.Y));
        });
        Add("number-to-bool", "阈值判断", Kind.Number, Kind.Bool,
            static (in DriverSampleContext d) => FromBool(d.Input.AsNumber() >= d.Parameter(Threshold).AsNumber()), Threshold);
        Add("bool-to-number", "布尔转数值", Kind.Bool, Kind.Number,
            static (in DriverSampleContext d) => d.Parameter(d.Input.AsBool() ? TrueNumber : FalseNumber), TrueNumber, FalseNumber);
        Add("bool-to-color", "条件选色", Kind.Bool, Kind.Color,
            static (in DriverSampleContext d) => d.Parameter(d.Input.AsBool() ? TrueColor : FalseColor), TrueColor, FalseColor);
        Add("bool-to-string", "条件文本", Kind.Bool, Kind.String,
            static (in DriverSampleContext d) => d.Parameter(d.Input.AsBool() ? TrueText : FalseText), TrueText, FalseText);
        Add("number-to-string", "格式化数值", Kind.Number, Kind.String, static (in DriverSampleContext d) => FromString(
            d.Parameter(Prefix).AsString() + d.Input.AsNumber().ToString(d.Parameter(Format).AsString(), CultureInfo.InvariantCulture)
            + d.Parameter(Suffix).AsString()), Format, Prefix, Suffix);
        Add("number-to-color", "渐变采样 / 灰度", Kind.Number, Kind.Color, MapColor, Mapping, Start, End);
        Add("color-to-number", "提取颜色通道", Kind.Color, Kind.Number, ExtractChannel, Channel);
        Add("color-to-string", "十六进制颜色", Kind.Color, Kind.String, static (in DriverSampleContext d) => FromString(d.Input.AsString()));
    }

    static bool IsGradient(ValueDriver d) => d.Parameter(Mapping).AsString() == "gradient";

    static DriverValue MapColor(in DriverSampleContext d) {
        double t = Math.Clamp(d.Input.AsNumber(), 0, 1);
        if (d.Parameter(Mapping).AsString() == "gradient")
            return FromColor(Interpolate(d.Parameter(Start).AsColor(), d.Parameter(End).AsColor(), t));
        byte gray = (byte)Math.Round(255 * t);
        return FromColor(Color.FromRgb(gray, gray, gray));
    }

    internal static Color Interpolate(Color a, Color b, double t) {
        byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(Lerp(a.A, b.A), Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
    }

    static DriverValue ExtractChannel(in DriverSampleContext d) {
        var color = d.Input.AsColor();
        double value = d.Parameter(Channel).AsString() switch {
            "red" => color.R,
            "green" => color.G,
            "blue" => color.B,
            "alpha" => color.A,
            _ => .2126 * color.R + .7152 * color.G + .0722 * color.B
        };
        return FromNumber(value / 255);
    }

    delegate DriverValue ConvertValue(in DriverSampleContext context);

    sealed class Converter(ConvertValue convert) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return convert(context);
        }

        public void Dispose() { }
    }
}
