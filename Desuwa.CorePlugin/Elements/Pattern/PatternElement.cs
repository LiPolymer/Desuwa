using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Pattern;

public enum PatternKind { Dots, Crosses, Grid, Rules }

public sealed partial class PatternElement : Element {
    internal const int MinPitch = 4, MaxPitch = 256;
    internal const int MinWeight = 1, MaxWeight = 50;
    internal const int MaxMotifAngle = 180;

    internal static readonly ModelField<PatternKind> KindField = new("kind", "图案类型",
        Properties.Enum(
            (PatternKind.Dots, "圆点"),
            (PatternKind.Crosses, "十字"),
            (PatternKind.Grid, "方格"),
            (PatternKind.Rules, "横线")),
        PatternKind.Dots, showInInspector: false);
    internal static readonly ModelField<double> PitchField = new("pitch", "间距",
        Properties.Number.WithRange(MinPitch, MaxPitch).WithStep(1, largeStep: 4, dragStep: 1).WithUnit("DIP").WithFormat("0.##"),
        24, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("pitch", "间距", MinPitch, MaxPitch, "DIP", defaultAmount: 8));
    internal static readonly ModelField<double> WeightPercentField = new("weightPercent", "粗细",
        Properties.Number.WithRange(MinWeight, MaxWeight).WithStep(1, largeStep: 5, dragStep: 1).WithUnit("%").WithFormat("0.##"),
        8, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("weightPercent", "粗细", MinWeight, MaxWeight, "%", defaultAmount: 4));
    internal static readonly ModelField<double> MotifAngleField = new("motifAngle", "单元角度",
        Properties.Number.WithRange(-MaxMotifAngle, MaxMotifAngle).WithStep(1, largeStep: 15, dragStep: 1).WithUnit("°").WithFormat("0.##"),
        0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("motifAngle", "单元角度", -MaxMotifAngle, MaxMotifAngle, "°", defaultAmount: 15));
    internal static readonly ModelField<Color> ColorField = new("color", "颜色",
        Properties.Color, Color.FromArgb(96, 255, 255, 255),
        drivable: true, showInInspector: false,
        slot: DriverSlot.Color("color", "颜色"));

    [ObservableProperty] public partial PatternKind Kind { get; set; } = PatternKind.Dots;
    [ObservableProperty] public partial double Pitch { get; set; } = 24;
    [ObservableProperty] public partial double WeightPercent { get; set; } = 8;
    [ObservableProperty] public partial double MotifAngle { get; set; }
    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(96, 255, 255, 255);
}
