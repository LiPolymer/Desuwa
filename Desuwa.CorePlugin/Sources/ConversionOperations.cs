using System.Globalization;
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
    static readonly ModelField<double> Threshold = new("threshold", "阈值 (≥)", Properties.Number.WithStep(.05), .5, drivable: true);
    static readonly ModelField<double> TrueNumber = new("true", "为真时", Properties.Number, 1, useSlotUnits: static _ => true, drivable: true);
    static readonly ModelField<double> FalseNumber = new("false", "为假时", Properties.Number, 0, useSlotUnits: static _ => true, drivable: true);
    static readonly ModelField<string> TrueText = new("true", "为真时", Properties.Text, "true", drivable: true);
    static readonly ModelField<string> FalseText = new("false", "为假时", Properties.Text, "false", drivable: true);
    static readonly ModelField<string> Format = new("format", "格式", Properties.Text.WithChoices([
        new("0.##", "自动 (最多两位小数)"), new("0", "整数"), new("0.0", "一位小数"),
        new("0.00", "两位小数"), new("0%", "百分比"), new("0.0%", "百分比 (一位小数)")
    ]), "0.##");
    static readonly ModelField<string> Prefix = new("prefix", "前缀", Properties.Text, "", drivable: true);
    static readonly ModelField<string> Suffix = new("suffix", "后缀", Properties.Text, "", drivable: true);
    static readonly ModelField<string> Mapping = new("mapping", "映射", Properties.Text.WithChoices([
        new("gradient", "渐变"), new("grayscale", "灰度")
    ]), "gradient");
    static readonly ModelField<Color> Start = new("start", "起点 (0)", Properties.Color, Colors.Black,
        visible: IsGradient, drivable: true, active: IsGradient);
    static readonly ModelField<Color> End = new("end", "终点 (1)", Properties.Color, Colors.DeepSkyBlue,
        visible: IsGradient, drivable: true, active: IsGradient);
    static readonly ModelField<Color> TrueColor = new("true", "为真时", Properties.Color, Colors.White, drivable: true);
    static readonly ModelField<Color> FalseColor = new("false", "为假时", Properties.Color, Colors.Black, drivable: true);
    static readonly ModelField<string> Channel = new("channel", "通道", Properties.Text.WithChoices([
        new("luma", "亮度"), new("red", "红"), new("green", "绿"), new("blue", "蓝"), new("alpha", "不透明度")
    ]), "luma");

    static readonly ModelField<string> Axis = new("axis", "分量", Properties.Text.WithChoices([
        new("x", "X"), new("y", "Y")
    ]), "x");

    internal static void Register(PluginBuilder builder) {
        DriverBuilder<T> Add<T>(string id, string label, Kind input, Kind output, ConvertValue convert)
            where T : Driver, new() =>
            builder.Driver<T>(id)
                .Catalog(label, "转换", static () => new FluentIcon { Icon = FluentGlyph.ArrowSwap, FontSize = 14 }).Input(input).Output(output).Activity(PresentationActivity.OnChange)
                .Summary(_ => $"{DriverMath.KindLabel(input)} → {DriverMath.KindLabel(output)}")
                .Runtime((_, _) => new Converter(convert));

        void AddSelection<T, TDriver>(string id, string label, Kind output, ModelField<T> whenTrue, ModelField<T> whenFalse)
            where TDriver : BoolSelectionDriver<T>, new() {
            DriverValue Select(in DriverSampleContext d) =>
                ModelField<T>.Pack(d.Parameter(d.Input.AsBool() ? whenTrue : whenFalse));

            Add<TDriver>(id, label, Kind.Bool, output, Select)
                .Field(whenTrue, static d => d.WhenTrue, static (d, v) => d.WhenTrue = v)
                .Field(whenFalse, static d => d.WhenFalse, static (d, v) => d.WhenFalse = v);
        }

        Add<BroadcastDriver>("number-to-vector2", "广播", Kind.Number, Kind.Vector2, static (in DriverSampleContext d) => {
            var n = d.Input.AsNumber();
            return FromVector(new(n, n));
        });
        Add<VectorComponentDriver>("vector2-component", "提取分量", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(d.Parameter(Axis) == "x" ? v.X : v.Y);
        }).Field(Axis, static d => d.Axis, static (d, v) => d.Axis = v);
        Add<VectorLengthDriver>("vector2-length", "长度", Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(double.Hypot(v.X, v.Y));
        });
        Add<ThresholdDriver>("number-to-bool", "阈值判断", Kind.Number, Kind.Bool,
            static (in DriverSampleContext d) => FromBool(d.Input.AsNumber() >= d.Parameter(Threshold)))
            .Field(Threshold, static d => d.Threshold, static (d, v) => d.Threshold = v);
        AddSelection<double, BoolToNumberDriver>("bool-to-number", "布尔转数值", Kind.Number, TrueNumber, FalseNumber);
        AddSelection<Color, BoolToColorDriver>("bool-to-color", "条件选色", Kind.Color, TrueColor, FalseColor);
        AddSelection<string, BoolToStringDriver>("bool-to-string", "条件文本", Kind.String, TrueText, FalseText);
        Add<FormatNumberDriver>("number-to-string", "格式化数值", Kind.Number, Kind.String, static (in DriverSampleContext d) => FromString(
            d.Parameter(Prefix) + d.Input.AsNumber().ToString(d.Parameter(Format), CultureInfo.InvariantCulture)
            + d.Parameter(Suffix)))
            .Field(Format, static d => d.Format, static (d, v) => d.Format = v)
            .Field(Prefix, static d => d.Prefix, static (d, v) => d.Prefix = v)
            .Field(Suffix, static d => d.Suffix, static (d, v) => d.Suffix = v);
        Add<MapColorDriver>("number-to-color", "渐变采样 / 灰度", Kind.Number, Kind.Color, MapColor)
            .Field(Mapping, static d => d.Mapping, static (d, v) => d.Mapping = v)
            .Field(Start, static d => d.Start, static (d, v) => d.Start = v)
            .Field(End, static d => d.End, static (d, v) => d.End = v);
        Add<ColorChannelDriver>("color-to-number", "提取颜色通道", Kind.Color, Kind.Number, ExtractChannel)
            .Field(Channel, static d => d.Channel, static (d, v) => d.Channel = v);
        Add<ColorHexDriver>("color-to-string", "十六进制颜色", Kind.Color, Kind.String, static (in DriverSampleContext d) => FromString(d.Input.AsString()));
    }

    static bool IsGradient(IDrivable d) => ((MapColorDriver)d).Mapping == "gradient";

    static DriverValue MapColor(in DriverSampleContext d) {
        double t = Math.Clamp(d.Input.AsNumber(), 0, 1);
        if (d.Parameter(Mapping) == "gradient")
            return FromColor(Interpolate(d.Parameter(Start), d.Parameter(End), t));
        byte gray = (byte)Math.Round(255 * t);
        return FromColor(Color.FromRgb(gray, gray, gray));
    }

    internal static Color Interpolate(Color a, Color b, double t) {
        byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(Lerp(a.A, b.A), Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
    }

    static DriverValue ExtractChannel(in DriverSampleContext d) {
        var color = d.Input.AsColor();
        double value = d.Parameter(Channel) switch {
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
