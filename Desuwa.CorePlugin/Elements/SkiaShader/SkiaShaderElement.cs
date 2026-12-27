using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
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

    internal static readonly ModelField<ShaderPreset> PresetField = new("preset", "预设效果",
        Properties.Enum(
            (ShaderPreset.MeshGradient, "流体网格渐变"),
            (ShaderPreset.Aurora, "极光夜幕"),
            (ShaderPreset.Nebula, "星云迷雾"),
            (ShaderPreset.Ripples, "水波涟漪"),
            (ShaderPreset.CyberGrid, "赛博网格"),
            (ShaderPreset.Halftone, "半调点阵"),
            (ShaderPreset.Custom, "自定义 SkSL")),
        ShaderPreset.MeshGradient, showInInspector: false);
    internal static readonly ModelField<Color> Color1Field = new("color1", "颜色 1", Properties.Color, ShaderPresets.DefaultColor1,
        drivable: true, showInInspector: false, slot: DriverSlot.Color("color1", "颜色 1"));
    internal static readonly ModelField<Color> Color2Field = new("color2", "颜色 2", Properties.Color, ShaderPresets.DefaultColor2,
        drivable: true, showInInspector: false, slot: DriverSlot.Color("color2", "颜色 2"));
    internal static readonly ModelField<Color> Color3Field = new("color3", "颜色 3", Properties.Color, ShaderPresets.DefaultColor3,
        drivable: true, showInInspector: false, slot: DriverSlot.Color("color3", "颜色 3"));
    internal static readonly ModelField<Color> Color4Field = new("color4", "颜色 4", Properties.Color, ShaderPresets.DefaultColor4,
        drivable: true, showInInspector: false, slot: DriverSlot.Color("color4", "颜色 4"));
    internal static readonly ModelField<double> SpeedField = new("speed", "速度",
        Properties.Number.WithRange(MinSpeed, MaxSpeed).WithStep(0.1, largeStep: 1, dragStep: 0.05).WithFormat("0.##"),
        1.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("speed", "速度", MinSpeed, MaxSpeed, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05));
    internal static readonly ModelField<double> ScaleField = new("scale", "缩放",
        Properties.Number.WithRange(MinScale, MaxScale).WithStep(0.1, largeStep: 1, dragStep: 0.05).WithFormat("0.##"),
        1.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("scale", "缩放", MinScale, MaxScale, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05));
    internal static readonly ModelField<double> IntensityField = new("intensity", "强度",
        Properties.Ratio, 0.7, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("intensity", "强度", MinIntensity, MaxIntensity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0"));
    internal static readonly ModelField<double> ComplexityField = new("complexity", "复杂度",
        Properties.Ratio, 0.5, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("complexity", "复杂度", MinComplexity, MaxComplexity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0"));
    internal static readonly ModelField<bool> IsPlayingField = new("isPlaying", "播放动画", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> PointerReactiveField = new("pointerReactive", "鼠标交互", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<string> CustomSkslField = new("customSksl", "SkSL 代码",
        Properties.Text.WithMultiline().WithMonospace().WithPlaceholder("输入 SkSL 代码…"),
        string.Empty, showInInspector: false);

    [ObservableProperty] public partial ShaderPreset Preset { get; set; } = ShaderPreset.MeshGradient;
    [ObservableProperty] public partial Color Color1 { get; set; } = ShaderPresets.DefaultColor1;
    [ObservableProperty] public partial Color Color2 { get; set; } = ShaderPresets.DefaultColor2;
    [ObservableProperty] public partial Color Color3 { get; set; } = ShaderPresets.DefaultColor3;
    [ObservableProperty] public partial Color Color4 { get; set; } = ShaderPresets.DefaultColor4;
    [ObservableProperty] public partial double Speed { get; set; } = 1.0;
    [ObservableProperty] public partial double Scale { get; set; } = 1.0;
    [ObservableProperty] public partial double Intensity { get; set; } = 0.7;
    [ObservableProperty] public partial double Complexity { get; set; } = 0.5;
    [ObservableProperty] public partial bool IsPlaying { get; set; } = true;
    [ObservableProperty] public partial bool PointerReactive { get; set; }
    [ObservableProperty] public partial string CustomSksl { get; set; } = string.Empty;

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
