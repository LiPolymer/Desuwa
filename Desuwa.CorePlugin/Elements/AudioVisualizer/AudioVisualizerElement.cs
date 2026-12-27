using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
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

[Element("audio-visualizer", "音频频谱", "视觉")]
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

    static readonly PropertyType<VisualizerStyle> StyleType = Properties.Enum(
        (VisualizerStyle.Bars, "柱状频谱"),
        (VisualizerStyle.MirrorWave, "对称波形"),
        (VisualizerStyle.Ring, "环形频谱"),
        (VisualizerStyle.Dots, "点阵矩阵"))
        .WithEditor(static (binding, ctx) => AudioVisualizerInspectorHelpers.EditStyle(binding, ctx.Lifetime));

    bool NotMirrorWave => Style != VisualizerStyle.MirrorWave;
    bool IsRing => Style == VisualizerStyle.Ring;
    bool NotRing => Style != VisualizerStyle.Ring;
    bool SupportsPeaks => Style is VisualizerStyle.Bars or VisualizerStyle.Dots;

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ModelProperty("style", "显示样式", Type = nameof(StyleType), ShowInInspector = false)]
    public partial VisualizerStyle Style { get; set; } = VisualizerStyle.Bars;
    [ModelProperty("barCount", "频段数量", PropertyKind.Integer, Min = MinBarCount, Max = MaxBarCount, ShowInInspector = false)]
    public partial int BarCount { get; set; } = 48;
    [ModelProperty("sensitivity", "灵敏度", PropertyKind.Number, Min = MinSensitivity, Max = MaxSensitivity, Step = 0.05, LargeStep = 0.25, DragStep = 0.05, Format = "0.##",
        ShowInInspector = false)]
    public partial double Sensitivity { get; set; } = 1.2;
    [ModelProperty("smoothing", "平滑阻尼", PropertyKind.Number, Min = MinSmoothing, Max = MaxSmoothing, Step = 0.01, LargeStep = 0.05, DragStep = 0.01, Format = "0.##",
        ShowInInspector = false)]
    public partial double Smoothing { get; set; } = 0.72;
    [ModelProperty("barSpacing", "条柱间距", PropertyKind.Number, Min = MinBarSpacing, Max = MaxBarSpacing, Step = 0.5, LargeStep = 2, DragStep = 0.5, Unit = "DIP", Format = "0.#",
        ShowInInspector = false, Visible = nameof(NotMirrorWave))]
    public partial double BarSpacing { get; set; } = 4.0;
    [ModelProperty("cornerRadius", "圆角半径", PropertyKind.Number, Min = MinCornerRadius, Max = MaxCornerRadius, Step = 0.5, LargeStep = 2, DragStep = 0.5, Unit = "DIP", Format = "0.#",
        ShowInInspector = false, Visible = nameof(NotMirrorWave))]
    public partial double CornerRadius { get; set; } = 4.0;
    [ModelProperty("ringInnerRadius", "内环比例", PropertyKind.Number, Min = MinRingInnerRadius, Max = MaxRingInnerRadius, Step = 0.01, LargeStep = 0.05, DragStep = 0.01, Format = "0.##",
        ShowInInspector = false, Visible = nameof(IsRing))]
    public partial double RingInnerRadius { get; set; } = 0.55;
    [ModelProperty("showPeaks", "显示峰值帽", ShowInInspector = false, Visible = nameof(SupportsPeaks))]
    public partial bool ShowPeaks { get; set; } = true;
    [ModelProperty("mirror", "对称镜像", ShowInInspector = false, Visible = nameof(NotRing))]
    public partial bool Mirror { get; set; }
    [ModelProperty("hideWhenSilent", "静音时淡出隐藏", ShowInInspector = false)]
    public partial bool HideWhenSilent { get; set; }
    public AudioVisualizerElement() {
        FillModel = new(this, () => OnPropertyChanged(nameof(Fill)), CreateDefaultFill());
        PeakFillModel = new(this, () => OnPropertyChanged(nameof(PeakFill)));
    }

    [Owned("fill")]
    public BrushModel FillModel { get; }
    [Owned("peakFill")]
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
