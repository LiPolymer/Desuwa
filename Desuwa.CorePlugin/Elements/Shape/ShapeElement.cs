using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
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

    internal static readonly ModelField<ShapeKind> KindField = new("kind", "图形类型",
        Properties.Enum(
            (ShapeKind.Rectangle, "矩形"),
            (ShapeKind.Ellipse, "椭圆"),
            (ShapeKind.Polygon, "多边形"),
            (ShapeKind.Star, "星形"),
            (ShapeKind.Line, "直线"),
            (ShapeKind.Arc, "圆弧"),
            (ShapeKind.CustomPath, "自定义路径")),
        ShapeKind.Rectangle, showInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角",
        Properties.Number.WithRange(MinCornerRadius, MaxCornerRadius).WithStep(1, largeStep: 8, dragStep: 1).WithUnit("DIP").WithFormat("0.##"),
        16, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("cornerRadius", "圆角", MinCornerRadius, MaxCornerRadius, "px", defaultAmount: 12));
    internal static readonly ModelField<double> StrokeThicknessField = new("strokeThickness", "描边粗细",
        Properties.Number.WithRange(MinStrokeThickness, MaxStrokeThickness).WithStep(0.1, largeStep: 1, dragStep: 0.2).WithUnit("DIP").WithFormat("0.##"),
        0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("strokeThickness", "描边粗细", MinStrokeThickness, MaxStrokeThickness, "px", defaultAmount: 4));
    internal static readonly ModelField<int> SidesField = new("sides", "边数 / 角数",
        Properties.Integer.WithRange(MinSides, MaxSides),
        6, showInInspector: false);
    internal static readonly ModelField<double> InnerRadiusRatioField = new("innerRadiusRatio", "内径比例",
        Properties.Number.WithRange(MinInnerRadiusRatio, MaxInnerRadiusRatio).WithStep(0.05, largeStep: 0.1, dragStep: 0.01).WithFormat("0.##"),
        0.45, showInInspector: false);
    internal static readonly ModelField<double> StartAngleField = new("startAngle", "起始角",
        Properties.Number.WithRange(MinAngle, MaxAngle).WithStep(1, largeStep: 15, dragStep: 1).WithUnit("°").WithFormat("0.##"),
        -90, showInInspector: false);
    internal static readonly ModelField<double> SweepAngleField = new("sweepAngle", "扫掠角",
        Properties.Number.WithRange(MinAngle, MaxAngle).WithStep(1, largeStep: 15, dragStep: 1).WithUnit("°").WithFormat("0.##"),
        270, showInInspector: false);
    internal static readonly ModelField<double> LineAngleField = new("lineAngle", "角度",
        Properties.Number.WithRange(MinLineAngle, MaxLineAngle).WithStep(1, largeStep: 15, dragStep: 1).WithUnit("°").WithFormat("0.##"),
        0, showInInspector: false);
    internal static readonly ModelField<bool> DashedField = new("dashed", "虚线描边", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<double> DashLengthField = new("dashLength", "虚线长度",
        Properties.Number.WithRange(MinDashLength, MaxDashLength).WithStep(0.5, largeStep: 4, dragStep: 0.5).WithFormat("0.##"),
        8, showInInspector: false);
    internal static readonly ModelField<double> DashGapField = new("dashGap", "虚线间隔",
        Properties.Number.WithRange(MinDashGap, MaxDashGap).WithStep(0.5, largeStep: 4, dragStep: 0.5).WithFormat("0.##"),
        6, showInInspector: false);
    internal static readonly ModelField<string> PathDataField = new("pathData", "SVG 路径数据",
        Properties.Text.WithMultiline().WithPlaceholder("例如 M 0,0 L 100,100"),
        string.Empty, showInInspector: false);
    internal static readonly ModelField<Stretch> PathStretchField = new("pathStretch", "路径缩放方式",
        Properties.Enum(
            (Stretch.None, "原始大小"),
            (Stretch.Fill, "拉伸填满"),
            (Stretch.Uniform, "等比适应"),
            (Stretch.UniformToFill, "等比填满")),
        Stretch.Uniform, showInInspector: false);

    [ObservableProperty] public partial ShapeKind Kind { get; set; } = ShapeKind.Rectangle;
    public ShapeElement() {
        FillModel = new(this, () => OnPropertyChanged(nameof(Fill)), new SolidSpec(Color.FromArgb(64, 255, 255, 255)));
        StrokeModel = new(this, () => OnPropertyChanged(nameof(Stroke)));
    }

    public BrushModel FillModel { get; }
    public BrushModel StrokeModel { get; }
    public BrushSpec? Fill { get => FillModel.Value; set => FillModel.Value = value; }
    public BrushSpec? Stroke { get => StrokeModel.Value; set => StrokeModel.Value = value; }
    [ObservableProperty] public partial double StrokeThickness { get; set; } = 0;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 16;
    [ObservableProperty] public partial int Sides { get; set; } = 6;
    [ObservableProperty] public partial double InnerRadiusRatio { get; set; } = 0.45;
    [ObservableProperty] public partial double StartAngle { get; set; } = -90;
    [ObservableProperty] public partial double SweepAngle { get; set; } = 270;
    [ObservableProperty] public partial double LineAngle { get; set; } = 0;
    [ObservableProperty] public partial bool Dashed { get; set; } = false;
    [ObservableProperty] public partial double DashLength { get; set; } = 8;
    [ObservableProperty] public partial double DashGap { get; set; } = 6;
    [ObservableProperty] public partial string PathData { get; set; } = string.Empty;
    [ObservableProperty] public partial Stretch PathStretch { get; set; } = Stretch.Uniform;

    internal static ShapeElement CreateDefault() => new() {
        Kind = ShapeKind.Rectangle,
        Fill = new SolidSpec(Color.FromArgb(64, 255, 255, 255)),
        Stroke = new SolidSpec(Color.FromArgb(140, 255, 255, 255)),
        StrokeThickness = 1.5,
        CornerRadius = 16
    };
}
