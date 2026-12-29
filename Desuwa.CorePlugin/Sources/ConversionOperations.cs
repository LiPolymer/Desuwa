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

[Driver("number-to-vector2", "广播", "转换")]
public sealed class BroadcastDriver : Driver { }

[Driver("vector2-length", "长度", "转换")]
public sealed class VectorLengthDriver : Driver { }

[Driver("color-to-string", "十六进制颜色", "转换")]
public sealed class ColorHexDriver : Driver { }

[Driver("vector2-component", "提取分量", "转换")]
public sealed partial class VectorComponentDriver : Driver {
    static readonly PropertyType<string> AxisType = Properties.Text.WithChoices([
        new("x", "X"), new("y", "Y")
    ]);

    [ModelProperty("分量", Type = nameof(AxisType))]
    public partial string Axis { get; set; } = "x";
}

[Driver("number-to-bool", "阈值判断", "转换")]
public sealed partial class ThresholdDriver : Driver {
    [ModelProperty("阈值 (≥)", Step = .05, Drivable = true)]
    public partial double Threshold { get; set; } = .5;
}

public abstract partial class BoolSelectionDriver<T>(T whenTrue, T whenFalse) : Driver {
    [ObservableProperty] public partial T WhenTrue { get; set; } = whenTrue;
    [ObservableProperty] public partial T WhenFalse { get; set; } = whenFalse;
}

[Driver("bool-to-number", "布尔转数值", "转换")]
public sealed class BoolToNumberDriver() : BoolSelectionDriver<double>(1, 0) { }

[Driver("bool-to-color", "条件选色", "转换")]
public sealed class BoolToColorDriver() : BoolSelectionDriver<Color>(Colors.White, Colors.Black) { }

[Driver("bool-to-string", "条件文本", "转换")]
public sealed class BoolToStringDriver() : BoolSelectionDriver<string>("true", "false") { }

[Driver("number-to-string", "格式化数值", "转换")]
public sealed partial class FormatNumberDriver : Driver {
    static readonly PropertyType<string> FormatType = Properties.Text.WithChoices([
        new("0.##", "自动 (最多两位小数)"), new("0", "整数"), new("0.0", "一位小数"),
        new("0.00", "两位小数"), new("0%", "百分比"), new("0.0%", "百分比 (一位小数)")
    ]);

    [ModelProperty("格式", Type = nameof(FormatType))]
    public partial string Format { get; set; } = "0.##";

    [ModelProperty("前缀", Drivable = true)]
    public partial string Prefix { get; set; } = "";

    [ModelProperty("后缀", Drivable = true)]
    public partial string Suffix { get; set; } = "";
}

[Driver("number-to-color", "渐变采样 / 灰度", "转换")]
public sealed partial class MapColorDriver : Driver {
    static readonly PropertyType<string> MappingType = Properties.Text.WithChoices([
        new("gradient", "渐变"), new("grayscale", "灰度")
    ]);

    [ModelProperty("映射", Type = nameof(MappingType))]
    public partial string Mapping { get; set; } = "gradient";

    [ModelProperty("起点 (0)", Drivable = true, Visible = nameof(IsGradient), Active = nameof(IsGradient))]
    public partial Color Start { get; set; } = Colors.Black;

    [ModelProperty("终点 (1)", Drivable = true, Visible = nameof(IsGradient), Active = nameof(IsGradient))]
    public partial Color End { get; set; } = Colors.DeepSkyBlue;

    bool IsGradient => Mapping == "gradient";
}

[Driver("color-to-number", "提取颜色通道", "转换")]
public sealed partial class ColorChannelDriver : Driver {
    static readonly PropertyType<string> ChannelType = Properties.Text.WithChoices([
        new("luma", "亮度"), new("red", "红"), new("green", "绿"), new("blue", "蓝"), new("alpha", "不透明度")
    ]);

    [ModelProperty("通道", Type = nameof(ChannelType))]
    public partial string Channel { get; set; } = "luma";
}

internal static class ConversionOperations {
    static readonly ModelField<double> TrueNumber = new("true", "为真时", Properties.Number, 1, useSlotUnits: static _ => true, drivable: true);
    static readonly ModelField<double> FalseNumber = new("false", "为假时", Properties.Number, 0, useSlotUnits: static _ => true, drivable: true);
    static readonly ModelField<string> TrueText = new("true", "为真时", Properties.Text, "true", drivable: true);
    static readonly ModelField<string> FalseText = new("false", "为假时", Properties.Text, "false", drivable: true);
    static readonly ModelField<Color> TrueColor = new("true", "为真时", Properties.Color, Colors.White, drivable: true);
    static readonly ModelField<Color> FalseColor = new("false", "为假时", Properties.Color, Colors.Black, drivable: true);

    internal static void Register(PluginBuilder builder) {
        DriverBuilder<T> Add<T>(Kind input, Kind output, ConvertValue convert)
            where T : Driver, new() =>
            builder.Driver<T>()
                .Icon(static () => new FluentIcon { Icon = FluentGlyph.ArrowSwap, FontSize = 14 }).Input(input).Output(output).Activity(PresentationActivity.OnChange)
                .Summary(_ => $"{DriverMath.KindLabel(input)} → {DriverMath.KindLabel(output)}")
                .Runtime((_, _) => new Converter(convert));

        void AddSelection<T, TDriver>(Kind output, ModelField<T> whenTrue, ModelField<T> whenFalse)
            where TDriver : BoolSelectionDriver<T>, new() {
            DriverValue Select(in DriverSampleContext d) =>
                ModelField<T>.Pack(d.Parameter(d.Input.AsBool() ? whenTrue : whenFalse));

            Add<TDriver>(Kind.Bool, output, Select)
                .Field(whenTrue, static d => d.WhenTrue, static (d, v) => d.WhenTrue = v)
                .Field(whenFalse, static d => d.WhenFalse, static (d, v) => d.WhenFalse = v);
        }

        Add<BroadcastDriver>(Kind.Number, Kind.Vector2, static (in DriverSampleContext d) => {
            var n = d.Input.AsNumber();
            return FromVector(new(n, n));
        });
        Add<VectorComponentDriver>(Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(d.Parameter(VectorComponentDriver.AxisField) == "x" ? v.X : v.Y);
        });
        Add<VectorLengthDriver>(Kind.Vector2, Kind.Number, static (in DriverSampleContext d) => {
            var v = d.Input.AsVector();
            return FromNumber(double.Hypot(v.X, v.Y));
        });
        Add<ThresholdDriver>(Kind.Number, Kind.Bool,
            static (in DriverSampleContext d) => FromBool(d.Input.AsNumber() >= d.Parameter(ThresholdDriver.ThresholdField)));
        AddSelection<double, BoolToNumberDriver>(Kind.Number, TrueNumber, FalseNumber);
        AddSelection<Color, BoolToColorDriver>(Kind.Color, TrueColor, FalseColor);
        AddSelection<string, BoolToStringDriver>(Kind.String, TrueText, FalseText);
        Add<FormatNumberDriver>(Kind.Number, Kind.String, static (in DriverSampleContext d) => FromString(
            d.Parameter(FormatNumberDriver.PrefixField) + d.Input.AsNumber().ToString(d.Parameter(FormatNumberDriver.FormatField), CultureInfo.InvariantCulture)
            + d.Parameter(FormatNumberDriver.SuffixField)));
        Add<MapColorDriver>(Kind.Number, Kind.Color, MapColor);
        Add<ColorChannelDriver>(Kind.Color, Kind.Number, ExtractChannel);
        Add<ColorHexDriver>(Kind.Color, Kind.String, static (in DriverSampleContext d) => FromString(d.Input.AsString()));
    }

    static DriverValue MapColor(in DriverSampleContext d) {
        double t = Math.Clamp(d.Input.AsNumber(), 0, 1);
        if (d.Parameter(MapColorDriver.MappingField) == "gradient")
            return FromColor(Interpolate(d.Parameter(MapColorDriver.StartField), d.Parameter(MapColorDriver.EndField), t));
        byte gray = (byte)Math.Round(255 * t);
        return FromColor(Color.FromRgb(gray, gray, gray));
    }

    internal static Color Interpolate(Color a, Color b, double t) {
        byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(Lerp(a.A, b.A), Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
    }

    static DriverValue ExtractChannel(in DriverSampleContext d) {
        var color = d.Input.AsColor();
        double value = d.Parameter(ColorChannelDriver.ChannelField) switch {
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
