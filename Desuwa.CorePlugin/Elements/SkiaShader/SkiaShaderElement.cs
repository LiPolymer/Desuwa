using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.SkiaShader;

public enum ShaderPreset {
    MeshGradient,
    Aurora,
    Nebula,
    Ripples,
    CyberGrid,
    Halftone,
    Custom
}

[Element("skia-shader", "着色器底纹", "视觉")]
public sealed partial class SkiaShaderElement : Element {
    internal const double MinSpeed = 0.0;
    internal const double MaxSpeed = 5.0;
    internal const double MinScale = 0.2;
    internal const double MaxScale = 5.0;
    internal const double MinIntensity = 0.0;
    internal const double MaxIntensity = 1.0;
    internal const double MinComplexity = 0.0;
    internal const double MaxComplexity = 1.0;
    internal const double StaticSpeedThreshold = 0.0001;

    static readonly PropertyType<ShaderPreset> PresetType = Properties.Enum(
        (ShaderPreset.MeshGradient, "流体网格渐变"),
        (ShaderPreset.Aurora, "极光夜幕"),
        (ShaderPreset.Nebula, "星云迷雾"),
        (ShaderPreset.Ripples, "水波涟漪"),
        (ShaderPreset.CyberGrid, "赛博网格"),
        (ShaderPreset.Halftone, "半调点阵"),
        (ShaderPreset.Custom, "自定义 SkSL"));
    static readonly DriverSlot Color1Slot = DriverSlot.Color("color1", "颜色 1");
    static readonly DriverSlot Color2Slot = DriverSlot.Color("color2", "颜色 2");
    static readonly DriverSlot Color3Slot = DriverSlot.Color("color3", "颜色 3");
    static readonly DriverSlot Color4Slot = DriverSlot.Color("color4", "颜色 4");
    static readonly DriverSlot SpeedSlot = DriverSlot.Number("speed", "速度", MinSpeed, MaxSpeed, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05);
    static readonly DriverSlot ScaleSlot = DriverSlot.Number("scale", "缩放", MinScale, MaxScale, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05);
    static readonly DriverSlot IntensitySlot = DriverSlot.Number("intensity", "强度", MinIntensity, MaxIntensity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0");
    static readonly DriverSlot ComplexitySlot = DriverSlot.Number("complexity", "复杂度", MinComplexity, MaxComplexity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0");

    [ModelProperty("preset", "预设效果", Type = nameof(PresetType), ShowInInspector = false)]
    public partial ShaderPreset Preset { get; set; } = ShaderPreset.MeshGradient;
    [ModelProperty("color1", "颜色 1", Drivable = true, ShowInInspector = false, Slot = nameof(Color1Slot))]
    public partial Color Color1 { get; set; } = ShaderPresets.DefaultColor1;
    [ModelProperty("color2", "颜色 2", Drivable = true, ShowInInspector = false, Slot = nameof(Color2Slot))]
    public partial Color Color2 { get; set; } = ShaderPresets.DefaultColor2;
    [ModelProperty("color3", "颜色 3", Drivable = true, ShowInInspector = false, Slot = nameof(Color3Slot))]
    public partial Color Color3 { get; set; } = ShaderPresets.DefaultColor3;
    [ModelProperty("color4", "颜色 4", Drivable = true, ShowInInspector = false, Slot = nameof(Color4Slot))]
    public partial Color Color4 { get; set; } = ShaderPresets.DefaultColor4;
    [ModelProperty("speed", "速度", PropertyKind.Number, Min = MinSpeed, Max = MaxSpeed, Step = 0.1, LargeStep = 1, DragStep = 0.05, Format = "0.##",
        Drivable = true, ShowInInspector = false, Slot = nameof(SpeedSlot))]
    public partial double Speed { get; set; } = 1.0;
    [ModelProperty("scale", "缩放", PropertyKind.Number, Min = MinScale, Max = MaxScale, Step = 0.1, LargeStep = 1, DragStep = 0.05, Format = "0.##",
        Drivable = true, ShowInInspector = false, Slot = nameof(ScaleSlot))]
    public partial double Scale { get; set; } = 1.0;
    [ModelProperty("intensity", "强度", PropertyKind.Ratio, Drivable = true, ShowInInspector = false, Slot = nameof(IntensitySlot))]
    public partial double Intensity { get; set; } = 0.7;
    [ModelProperty("complexity", "复杂度", PropertyKind.Ratio, Drivable = true, ShowInInspector = false, Slot = nameof(ComplexitySlot))]
    public partial double Complexity { get; set; } = 0.5;
    [ModelProperty("isPlaying", "播放动画", ShowInInspector = false)]
    public partial bool IsPlaying { get; set; } = true;
    [ModelProperty("pointerReactive", "鼠标交互", ShowInInspector = false)]
    public partial bool PointerReactive { get; set; }
    [ModelProperty("customSksl", "SkSL 代码", Multiline = true, Monospace = true, Placeholder = "输入 SkSL 代码…", ShowInInspector = false)]
    public partial string CustomSksl { get; set; } = string.Empty;

    public string? CompileError { get; private set; }
    internal event Action? CompileErrorChanged;

    public override PresentationActivity Activity =>
        IsPlaying && Speed > StaticSpeedThreshold
            ? PresentationActivity.Animated
            : PresentationActivity.Static;

    public void ApplyPresetDefaults(ShaderPreset preset) {
        var config = ShaderPresets.GetDefaults(preset);
        Preset = preset;
        Color1 = config.Color1;
        Color2 = config.Color2;
        Color3 = config.Color3;
        Color4 = config.Color4;
        Speed = config.Speed;
        Scale = config.Scale;
        Intensity = config.Intensity;
        Complexity = config.Complexity;
        if (preset == ShaderPreset.Custom && string.IsNullOrWhiteSpace(CustomSksl))
            CustomSksl = ShaderPresets.CustomStarterTemplate;
    }

    internal void ApplyPresetColors(ShaderPreset preset) {
        var config = ShaderPresets.GetDefaults(preset);
        Color1 = config.Color1;
        Color2 = config.Color2;
        Color3 = config.Color3;
        Color4 = config.Color4;
    }

    internal void SetCompileError(string? error) {
        var normalized = string.IsNullOrWhiteSpace(error) ? null : error.Trim();
        if (CompileError == normalized)
            return;
        CompileError = normalized;
        CompileErrorChanged?.Invoke();
    }
}
