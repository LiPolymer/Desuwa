using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Shape;

public enum ShapeKind {
    Rectangle,
    Ellipse,
    Polygon,
    Star,
    Line,
    Arc,
    CustomPath
}

[Element("shape", "图形", "图形")]
public sealed partial class ShapeElement : Element {
    internal const double MinStrokeThickness = 0;
    internal const double MaxStrokeThickness = 64;
    internal const double MinCornerRadius = 0;
    internal const double MaxCornerRadius = 512;
    internal const int MinSides = 3;
    internal const int MaxSides = 24;
    internal const double MinInnerRadiusRatio = 0.1;
    internal const double MaxInnerRadiusRatio = 0.95;
    internal const double MinAngle = -360;
    internal const double MaxAngle = 360;
    internal const double MinLineAngle = 0;
    internal const double MaxLineAngle = 360;
    internal const double MinDashLength = 0.5;
    internal const double MaxDashLength = 256;
    internal const double MinDashGap = 0;
    internal const double MaxDashGap = 256;

    static readonly PropertyType<ShapeKind> KindType = Properties.Enum(
        (ShapeKind.Rectangle, "矩形"),
        (ShapeKind.Ellipse, "椭圆"),
        (ShapeKind.Polygon, "多边形"),
        (ShapeKind.Star, "星形"),
        (ShapeKind.Line, "直线"),
        (ShapeKind.Arc, "圆弧"),
        (ShapeKind.CustomPath, "自定义路径"));
    static readonly DriverSlot CornerRadiusSlot = DriverSlot.Number("cornerRadius", "圆角", MinCornerRadius, MaxCornerRadius, "px", defaultAmount: 12);
    static readonly DriverSlot StrokeThicknessSlot = DriverSlot.Number("strokeThickness", "描边粗细", MinStrokeThickness, MaxStrokeThickness, "px", defaultAmount: 4);

    bool IsRectangle => Kind == ShapeKind.Rectangle;
    bool HasSides => Kind is ShapeKind.Polygon or ShapeKind.Star;
    bool IsStar => Kind == ShapeKind.Star;
    bool IsArc => Kind == ShapeKind.Arc;
    bool IsLine => Kind == ShapeKind.Line;
    bool IsCustomPath => Kind == ShapeKind.CustomPath;

    [ModelProperty("kind", "图形类型", Type = nameof(KindType), ShowInInspector = false)]
    public partial ShapeKind Kind { get; set; } = ShapeKind.Rectangle;

    public ShapeElement() {
        FillModel = new(this, () => OnPropertyChanged(nameof(Fill)), new SolidSpec(Color.FromArgb(64, 255, 255, 255)));
        StrokeModel = new(this, () => OnPropertyChanged(nameof(Stroke)));
    }

    [Owned("fill")]
    public BrushModel FillModel { get; }
    [Owned("stroke")]
    public BrushModel StrokeModel { get; }
    public BrushSpec? Fill { get => FillModel.Value; set => FillModel.Value = value; }
    public BrushSpec? Stroke { get => StrokeModel.Value; set => StrokeModel.Value = value; }

    [ModelProperty("cornerRadius", "圆角", PropertyKind.Number, Min = MinCornerRadius, Max = MaxCornerRadius, Step = 1, LargeStep = 8, DragStep = 1, Unit = "DIP", Format = "0.##",
        Drivable = true, ShowInInspector = false, Visible = nameof(IsRectangle), Slot = nameof(CornerRadiusSlot))]
    public partial double CornerRadius { get; set; } = 16;
    [ModelProperty("strokeThickness", "描边粗细", PropertyKind.Number, Min = MinStrokeThickness, Max = MaxStrokeThickness, Step = 0.1, LargeStep = 1, DragStep = 0.2, Unit = "DIP", Format = "0.##",
        Drivable = true, ShowInInspector = false, Slot = nameof(StrokeThicknessSlot))]
    public partial double StrokeThickness { get; set; } = 0;
    [ModelProperty("sides", "边数 / 角数", PropertyKind.Integer, Min = MinSides, Max = MaxSides, ShowInInspector = false, Visible = nameof(HasSides))]
    public partial int Sides { get; set; } = 6;
    [ModelProperty("innerRadiusRatio", "内径比例", PropertyKind.Number, Min = MinInnerRadiusRatio, Max = MaxInnerRadiusRatio, Step = 0.05, LargeStep = 0.1, DragStep = 0.01, Format = "0.##",
        ShowInInspector = false, Visible = nameof(IsStar))]
    public partial double InnerRadiusRatio { get; set; } = 0.45;
    [ModelProperty("startAngle", "起始角", PropertyKind.Number, Min = MinAngle, Max = MaxAngle, Step = 1, LargeStep = 15, DragStep = 1, Unit = "°", Format = "0.##",
        ShowInInspector = false, Visible = nameof(IsArc))]
    public partial double StartAngle { get; set; } = -90;
    [ModelProperty("sweepAngle", "扫掠角", PropertyKind.Number, Min = MinAngle, Max = MaxAngle, Step = 1, LargeStep = 15, DragStep = 1, Unit = "°", Format = "0.##",
        ShowInInspector = false, Visible = nameof(IsArc))]
    public partial double SweepAngle { get; set; } = 270;
    [ModelProperty("lineAngle", "角度", PropertyKind.Number, Min = MinLineAngle, Max = MaxLineAngle, Step = 1, LargeStep = 15, DragStep = 1, Unit = "°", Format = "0.##",
        ShowInInspector = false, Visible = nameof(IsLine))]
    public partial double LineAngle { get; set; } = 0;
    [ModelProperty("dashed", "虚线描边", ShowInInspector = false)]
    public partial bool Dashed { get; set; } = false;
    [ModelProperty("dashLength", "虚线长度", PropertyKind.Number, Min = MinDashLength, Max = MaxDashLength, Step = 0.5, LargeStep = 4, DragStep = 0.5, Format = "0.##",
        ShowInInspector = false, Visible = nameof(Dashed))]
    public partial double DashLength { get; set; } = 8;
    [ModelProperty("dashGap", "虚线间隔", PropertyKind.Number, Min = MinDashGap, Max = MaxDashGap, Step = 0.5, LargeStep = 4, DragStep = 0.5, Format = "0.##",
        ShowInInspector = false, Visible = nameof(Dashed))]
    public partial double DashGap { get; set; } = 6;
    [ModelProperty("pathData", "SVG 路径数据", Multiline = true, Placeholder = "例如 M 0,0 L 100,100", ShowInInspector = false, Visible = nameof(IsCustomPath))]
    public partial string PathData { get; set; } = string.Empty;
    [ModelProperty("pathStretch", "路径缩放方式", Type = "CoreProperties.Stretch", ShowInInspector = false, Visible = nameof(IsCustomPath))]
    public partial Stretch PathStretch { get; set; } = Stretch.Uniform;

    internal static ShapeElement CreateDefault() => new() {
        Kind = ShapeKind.Rectangle,
        Fill = new SolidSpec(Color.FromArgb(64, 255, 255, 255)),
        Stroke = new SolidSpec(Color.FromArgb(140, 255, 255, 255)),
        StrokeThickness = 1.5,
        CornerRadius = 16
    };
}
