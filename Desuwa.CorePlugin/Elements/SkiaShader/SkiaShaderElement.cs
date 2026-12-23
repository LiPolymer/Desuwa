using System.Text.Json;
using System.Text.Json.Nodes;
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

    internal static readonly ModelField<Color> Color1Field = new("color1", "颜色 1", ShaderPresets.DefaultColor1,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Color("color1", "颜色 1"));
    internal static readonly ModelField<Color> Color2Field = new("color2", "颜色 2", ShaderPresets.DefaultColor2,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Color("color2", "颜色 2"));
    internal static readonly ModelField<Color> Color3Field = new("color3", "颜色 3", ShaderPresets.DefaultColor3,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Color("color3", "颜色 3"));
    internal static readonly ModelField<Color> Color4Field = new("color4", "颜色 4", ShaderPresets.DefaultColor4,
        Drivable: true, ShowInInspector: false, Slot: DriverSlot.Color("color4", "颜色 4"));
    internal static readonly ModelField<double> SpeedField = new("speed", "速度", 1.0,
        MinSpeed, MaxSpeed, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("speed", "速度", MinSpeed, MaxSpeed, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05));
    internal static readonly ModelField<double> ScaleField = new("scale", "缩放", 1.0,
        MinScale, MaxScale, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("scale", "缩放", MinScale, MaxScale, defaultAmount: 0.5, smallChange: 0.1, dragStep: 0.05));
    internal static readonly ModelField<double> IntensityField = new("intensity", "强度", 0.7,
        MinIntensity, MaxIntensity, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("intensity", "强度", MinIntensity, MaxIntensity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0"));
    internal static readonly ModelField<double> ComplexityField = new("complexity", "复杂度", 0.5,
        MinComplexity, MaxComplexity, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("complexity", "复杂度", MinComplexity, MaxComplexity, "%", displayScale: 100, defaultAmount: 0.2, smallChange: 5, dragStep: 1, format: "0"));
    internal static readonly ModelField<bool> IsPlayingField = new("isPlaying", "播放动画", true, ShowInInspector: false);
    internal static readonly ModelField<bool> PointerReactiveField = new("pointerReactive", "鼠标交互", false, ShowInInspector: false);
    internal static readonly ModelField<string> CustomSkslField = new("customSksl", "SkSL 代码", string.Empty, ShowInInspector: false);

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

internal static class SkiaShaderState {
    internal static void Write(SkiaShaderElement shader, JsonObject data) {
        data["preset"] = Enum.GetName(shader.Preset)
            ?? throw new JsonException("Invalid shader preset.");
    }

    internal static void Read(SkiaShaderElement shader, JsonObject data) {
        var presetName = CorePlugin.Required<string>(data, "preset");
        if (!Enum.TryParse<ShaderPreset>(presetName, out var preset) || Enum.GetName(preset) != presetName)
            throw new JsonException("Invalid shader preset.");
        shader.Preset = preset;
    }
}
