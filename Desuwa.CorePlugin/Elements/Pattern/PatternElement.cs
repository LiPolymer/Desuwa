using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Pattern;

public enum PatternKind { Dots, Crosses, Grid, Rules }

[Element("pattern", "平铺图案", "图形")]
public sealed partial class PatternElement : Element {
    internal const int MinPitch = 4, MaxPitch = 256;
    internal const int MinWeight = 1, MaxWeight = 50;
    internal const int MaxMotifAngle = 180;

    static readonly PropertyType<PatternKind> KindType = Properties.Enum(
        (PatternKind.Dots, "圆点"),
        (PatternKind.Crosses, "十字"),
        (PatternKind.Grid, "方格"),
        (PatternKind.Rules, "横线"));
    static readonly DriverSlot PitchSlot = DriverSlot.Number("pitch", "间距", MinPitch, MaxPitch, "DIP", defaultAmount: 8);
    static readonly DriverSlot WeightPercentSlot = DriverSlot.Number("weightPercent", "粗细", MinWeight, MaxWeight, "%", defaultAmount: 4);
    static readonly DriverSlot MotifAngleSlot = DriverSlot.Number("motifAngle", "单元角度", -MaxMotifAngle, MaxMotifAngle, "°", defaultAmount: 15);
    static readonly DriverSlot ColorSlot = DriverSlot.Color("color", "颜色");

    bool HasMotifAngle => Kind != PatternKind.Dots;

    [ModelProperty("kind", "图案类型", Type = nameof(KindType), ShowInInspector = false)]
    public partial PatternKind Kind { get; set; } = PatternKind.Dots;
    [ModelProperty("pitch", "间距", PropertyKind.Number, Min = MinPitch, Max = MaxPitch, Step = 1, LargeStep = 4, DragStep = 1, Unit = "DIP", Format = "0.##",
        Drivable = true, ShowInInspector = false, Slot = nameof(PitchSlot))]
    public partial double Pitch { get; set; } = 24;
    [ModelProperty("weightPercent", "粗细", PropertyKind.Number, Min = MinWeight, Max = MaxWeight, Step = 1, LargeStep = 5, DragStep = 1, Unit = "%", Format = "0.##",
        Drivable = true, ShowInInspector = false, Slot = nameof(WeightPercentSlot))]
    public partial double WeightPercent { get; set; } = 8;
    [ModelProperty("motifAngle", "单元角度", PropertyKind.Number, Min = -MaxMotifAngle, Max = MaxMotifAngle, Step = 1, LargeStep = 15, DragStep = 1, Unit = "°", Format = "0.##",
        Drivable = true, ShowInInspector = false, Visible = nameof(HasMotifAngle), Slot = nameof(MotifAngleSlot))]
    public partial double MotifAngle { get; set; }
    [ModelProperty("color", "颜色", PropertyKind.Color, Drivable = true, ShowInInspector = false, Slot = nameof(ColorSlot))]
    public partial Color Color { get; set; } = Color.FromArgb(96, 255, 255, 255);
}
