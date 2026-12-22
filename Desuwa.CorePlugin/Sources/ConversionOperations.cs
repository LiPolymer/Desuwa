using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using static Desuwa.Framework.Driving.DriverValue;
using Kind = Desuwa.Framework.Driving.DriverValueKind;

namespace Desuwa.CorePlugin.Sources;

public sealed class BroadcastDriver : Driver { }
public sealed class VectorLengthDriver : Driver { }
public sealed class ColorHexDriver : Driver { }

public sealed partial class VectorComponentDriver : Driver {
    [ObservableProperty] public partial string Axis { get; set; } = "x";
}

public sealed partial class ThresholdDriver : Driver {
    [ObservableProperty] public partial double Threshold { get; set; } = .5;
}

public abstract partial class BoolSelectionDriver<T>(T whenTrue, T whenFalse) : Driver {
    [ObservableProperty] public partial T WhenTrue { get; set; } = whenTrue;
    [ObservableProperty] public partial T WhenFalse { get; set; } = whenFalse;
}

public sealed class BoolToNumberDriver() : BoolSelectionDriver<double>(1, 0) { }
public sealed class BoolToColorDriver() : BoolSelectionDriver<Color>(Colors.White, Colors.Black) { }
public sealed class BoolToStringDriver() : BoolSelectionDriver<string>("true", "false") { }

public sealed partial class FormatNumberDriver : Driver {
    [ObservableProperty] public partial string Format { get; set; } = "0.##";
    [ObservableProperty] public partial string Prefix { get; set; } = "";
    [ObservableProperty] public partial string Suffix { get; set; } = "";
}

public sealed partial class MapColorDriver : Driver {
    [ObservableProperty] public partial string Mapping { get; set; } = "gradient";
    [ObservableProperty] public partial Color Start { get; set; } = Colors.Black;
    [ObservableProperty] public partial Color End { get; set; } = Colors.DeepSkyBlue;
}

public sealed partial class ColorChannelDriver : Driver {
    [ObservableProperty] public partial string Channel { get; set; } = "luma";
}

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
        DriverBuilder<T> Add<T>(string id, string label, Kind input, Kind output, ConvertValue convert)
            where T : Driver, new() =>
            builder.Driver<T>(id)
                .Catalog(label, "转换", "ArrowSwap").Input(input).Output(output).Activity(PresentationActivity.OnChange)
                .Summary(_ => $"{DriverMath.KindLabel(input)} → {DriverMath.KindLabel(output)}")
                .Runtime((_, _) => new Converter(convert));

        void AddSelection<T, TDriver>(string id, string label, Kind output, DriverParameter whenTrue, DriverParameter whenFalse,
            Func<T, DriverValue> pack, Func<DriverValue, T> unpack) where TDriver : BoolSelectionDriver<T>, new() =>
            Add<TDriver>(id, label, Kind.Bool, output,
                static (in DriverSampleContext d) => d.Parameter(d.Input.AsBool() ? "true" : "false"))
                .Field(whenTrue, d => pack(d.WhenTrue), (d, v) => d.WhenTrue = unpack(v))
                .Field(whenFalse, d => pack(d.WhenFalse), (d, v) => d.WhenFalse = unpack(v));

        Add<BroadcastDriver>("number-to-vector2", "广播", Kind.Number, Kind.Vector2, static (in DriverSampleContext d) => {
            var n = d.Input.AsNumber();
            return FromVector(new(n, n));
        });
        Add<VectorComponentDriver>("vector2-component", "提取分量", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(d.Parameter(Axis).AsString() == "x" ? v.X : v.Y);
        }).Field(Axis, static d => FromString(d.Axis), static (d, v) => d.Axis = v.AsString());
        Add<VectorLengthDriver>("vector2-length", "长度", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(double.Hypot(v.X, v.Y));
        });
        Add<ThresholdDriver>("number-to-bool", "阈值判断", Kind.Number, Kind.Bool,
            static (in DriverSampleContext d) => FromBool(d.Input.AsNumber() >= d.Parameter(Threshold).AsNumber()))
            .Field(Threshold, static d => FromNumber(d.Threshold), static (d, v) => d.Threshold = v.AsNumber());
        AddSelection<double, BoolToNumberDriver>("bool-to-number", "布尔转数值", Kind.Number, TrueNumber, FalseNumber,
            FromNumber, static v => v.AsNumber());
        AddSelection<Color, BoolToColorDriver>("bool-to-color", "条件选色", Kind.Color, TrueColor, FalseColor,
            FromColor, static v => v.AsColor());
        AddSelection<string, BoolToStringDriver>("bool-to-string", "条件文本", Kind.String, TrueText, FalseText,
            FromString, static v => v.AsString());
        Add<FormatNumberDriver>("number-to-string", "格式化数值", Kind.Number, Kind.String, static (in DriverSampleContext d) => FromString(
            d.Parameter(Prefix).AsString() + d.Input.AsNumber().ToString(d.Parameter(Format).AsString(), CultureInfo.InvariantCulture)
            + d.Parameter(Suffix).AsString()))
            .Field(Format, static d => FromString(d.Format), static (d, v) => d.Format = v.AsString())
            .Field(Prefix, static d => FromString(d.Prefix), static (d, v) => d.Prefix = v.AsString())
            .Field(Suffix, static d => FromString(d.Suffix), static (d, v) => d.Suffix = v.AsString());
        Add<MapColorDriver>("number-to-color", "渐变采样 / 灰度", Kind.Number, Kind.Color, MapColor)
            .Field(Mapping, static d => FromString(d.Mapping), static (d, v) => d.Mapping = v.AsString())
            .Field(Start, static d => FromColor(d.Start), static (d, v) => d.Start = v.AsColor())
            .Field(End, static d => FromColor(d.End), static (d, v) => d.End = v.AsColor());
        Add<ColorChannelDriver>("color-to-number", "提取颜色通道", Kind.Color, Kind.Number, ExtractChannel)
            .Field(Channel, static d => FromString(d.Channel), static (d, v) => d.Channel = v.AsString());
        Add<ColorHexDriver>("color-to-string", "十六进制颜色", Kind.Color, Kind.String, static (in DriverSampleContext d) => FromString(d.Input.AsString()));
    }

    static bool IsGradient(Driver d) => ((MapColorDriver)d).Mapping == "gradient";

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
