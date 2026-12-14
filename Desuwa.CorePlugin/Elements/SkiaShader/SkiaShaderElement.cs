using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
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
        data["color1"] = FormatColor(shader.Color1);
        data["color2"] = FormatColor(shader.Color2);
        data["color3"] = FormatColor(shader.Color3);
        data["color4"] = FormatColor(shader.Color4);
        data["speed"] = Validate(shader.Speed, "speed", SkiaShaderElement.MinSpeed, SkiaShaderElement.MaxSpeed);
        data["scale"] = Validate(shader.Scale, "scale", SkiaShaderElement.MinScale, SkiaShaderElement.MaxScale);
        data["intensity"] = Validate(shader.Intensity, "intensity", SkiaShaderElement.MinIntensity, SkiaShaderElement.MaxIntensity);
        data["complexity"] = Validate(shader.Complexity, "complexity", SkiaShaderElement.MinComplexity, SkiaShaderElement.MaxComplexity);
        data["isPlaying"] = shader.IsPlaying;
        data["pointerReactive"] = shader.PointerReactive;
        data["customSksl"] = shader.CustomSksl ?? string.Empty;
    }

    internal static void Read(SkiaShaderElement shader, JsonObject data) {
        var presetName = CorePlugin.Required<string>(data, "preset");
        if (!Enum.TryParse<ShaderPreset>(presetName, out var preset) || Enum.GetName(preset) != presetName)
            throw new JsonException("Invalid shader preset.");

        var color1 = BrushState.ReadColor(data, "color1");
        var color2 = BrushState.ReadColor(data, "color2");
        var color3 = BrushState.ReadColor(data, "color3");
        var color4 = BrushState.ReadColor(data, "color4");
        var speed = Validate(CorePlugin.Required<double>(data, "speed"), "speed",
            SkiaShaderElement.MinSpeed, SkiaShaderElement.MaxSpeed);
        var scale = Validate(CorePlugin.Required<double>(data, "scale"), "scale",
            SkiaShaderElement.MinScale, SkiaShaderElement.MaxScale);
        var intensity = Validate(CorePlugin.Required<double>(data, "intensity"), "intensity",
            SkiaShaderElement.MinIntensity, SkiaShaderElement.MaxIntensity);
        var complexity = Validate(CorePlugin.Required<double>(data, "complexity"), "complexity",
            SkiaShaderElement.MinComplexity, SkiaShaderElement.MaxComplexity);
        var isPlaying = CorePlugin.Required<bool>(data, "isPlaying");
        var pointerReactive = CorePlugin.Required<bool>(data, "pointerReactive");
        var customSksl = CorePlugin.Required<string>(data, "customSksl");

        shader.Preset = preset;
        shader.Color1 = color1;
        shader.Color2 = color2;
        shader.Color3 = color3;
        shader.Color4 = color4;
        shader.Speed = speed;
        shader.Scale = scale;
        shader.Intensity = intensity;
        shader.Complexity = complexity;
        shader.IsPlaying = isPlaying;
        shader.PointerReactive = pointerReactive;
        shader.CustomSksl = customSksl;
    }

    static string FormatColor(Color color) => $"#{color.ToUInt32():X8}";

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}
