using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.AudioVisualizer;

public enum VisualizerStyle {
    Bars,
    MirrorWave,
    Ring,
    Dots
}

public sealed partial class AudioVisualizerElement : Element {
    internal const int MinBarCount = 8;
    internal const int MaxBarCount = 128;
    internal const double MinSensitivity = 0.2;
    internal const double MaxSensitivity = 4.0;
    internal const double MinSmoothing = 0.0;
    internal const double MaxSmoothing = 0.95;
    internal const double MinBarSpacing = 0.0;
    internal const double MaxBarSpacing = 24.0;
    internal const double MinCornerRadius = 0.0;
    internal const double MaxCornerRadius = 32.0;
    internal const double MinRingInnerRadius = 0.15;
    internal const double MaxRingInnerRadius = 0.85;

    internal static readonly ModelField<VisualizerStyle> StyleField = new("style", "显示样式",
        Properties.Enum(
            (VisualizerStyle.Bars, "柱状频谱"),
            (VisualizerStyle.MirrorWave, "对称波形"),
            (VisualizerStyle.Ring, "环形频谱"),
            (VisualizerStyle.Dots, "点阵矩阵")),
        VisualizerStyle.Bars, showInInspector: false);
    internal static readonly ModelField<int> BarCountField = new("barCount", "频段数量",
        Properties.Integer.WithRange(MinBarCount, MaxBarCount),
        48, showInInspector: false);
    internal static readonly ModelField<double> SensitivityField = new("sensitivity", "灵敏度",
        Properties.Number.WithRange(MinSensitivity, MaxSensitivity).WithStep(0.05, largeStep: 0.25, dragStep: 0.05).WithFormat("0.##"),
        1.2, showInInspector: false);
    internal static readonly ModelField<double> SmoothingField = new("smoothing", "平滑阻尼",
        Properties.Number.WithRange(MinSmoothing, MaxSmoothing).WithStep(0.01, largeStep: 0.05, dragStep: 0.01).WithFormat("0.##"),
        0.72, showInInspector: false);
    internal static readonly ModelField<double> BarSpacingField = new("barSpacing", "条柱间距",
        Properties.Number.WithRange(MinBarSpacing, MaxBarSpacing).WithStep(0.5, largeStep: 2, dragStep: 0.5).WithUnit("DIP").WithFormat("0.#"),
        4.0, showInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角半径",
        Properties.Number.WithRange(MinCornerRadius, MaxCornerRadius).WithStep(0.5, largeStep: 2, dragStep: 0.5).WithUnit("DIP").WithFormat("0.#"),
        4.0, showInInspector: false);
    internal static readonly ModelField<double> RingInnerRadiusField = new("ringInnerRadius", "内环比例",
        Properties.Number.WithRange(MinRingInnerRadius, MaxRingInnerRadius).WithStep(0.01, largeStep: 0.05, dragStep: 0.01).WithFormat("0.##"),
        0.55, showInInspector: false);
    internal static readonly ModelField<bool> ShowPeaksField = new("showPeaks", "显示峰值帽", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> MirrorField = new("mirror", "对称镜像", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<bool> HideWhenSilentField = new("hideWhenSilent", "静音时淡出隐藏", Properties.Boolean, false, showInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ObservableProperty] public partial VisualizerStyle Style { get; set; } = VisualizerStyle.Bars;
    [ObservableProperty] public partial int BarCount { get; set; } = 48;
    [ObservableProperty] public partial double Sensitivity { get; set; } = 1.2;
    [ObservableProperty] public partial double Smoothing { get; set; } = 0.72;
    [ObservableProperty] public partial double BarSpacing { get; set; } = 4.0;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 4.0;
    [ObservableProperty] public partial bool ShowPeaks { get; set; } = true;
    [ObservableProperty] public partial bool Mirror { get; set; }
    [ObservableProperty] public partial bool HideWhenSilent { get; set; }
    [ObservableProperty] public partial double RingInnerRadius { get; set; } = 0.55;
    public AudioVisualizerElement() {
        FillModel = new(this, () => OnPropertyChanged(nameof(Fill)), CreateDefaultFill());
        PeakFillModel = new(this, () => OnPropertyChanged(nameof(PeakFill)));
    }

    public BrushModel FillModel { get; }
    public BrushModel PeakFillModel { get; }
    public BrushSpec? Fill { get => FillModel.Value; set => FillModel.Value = value; }
    public BrushSpec? PeakFill { get => PeakFillModel.Value; set => PeakFillModel.Value = value; }

    internal static BrushSpec CreateDefaultFill() => new LinearSpec(
        [
            new ColorStop(0.0, Color.Parse("#FF22D3EE")),
            new ColorStop(0.5, Color.Parse("#FF6366F1")),
            new ColorStop(1.0, Color.Parse("#FFA855F7"))
        ],
        new Point(0, 1),
        new Point(1, 0));
}
