using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Shader;

public sealed partial class ShaderElement : Element {
    internal const double MaxSpeed = 5;
    internal const double MinScale = 0.2;
    internal const double MaxScale = 5;

    [ObservableProperty] public partial ShaderPreset Preset { get; set; } = ShaderPreset.Aurora;
    [ObservableProperty] public partial string CustomCode { get; set; } = ShaderPresets.Aurora;
    [ObservableProperty] public partial Color PrimaryColor { get; set; } = Color.FromArgb(255, 27, 77, 255);
    [ObservableProperty] public partial Color SecondaryColor { get; set; } = Color.FromArgb(255, 155, 44, 255);
    [ObservableProperty] public partial Color AccentColor { get; set; } = Color.FromArgb(255, 0, 229, 196);
    [ObservableProperty] public partial double Speed { get; set; } = 1;
    [ObservableProperty] public partial double Scale { get; set; } = 1;

    // Non-serialized diagnostic state so editing custom SKSL never marks the document dirty on compile errors.
    internal string? CompileError { get; private set; }
    internal event Action? CompileErrorChanged;

    internal void SetCompileError(string? error) {
        if (CompileError == error)
            return;
        CompileError = error;
        CompileErrorChanged?.Invoke();
    }
}

internal static class ShaderState {
    internal static void Write(ShaderElement shader, JsonObject data) {
        data["preset"] = shader.Preset switch {
            ShaderPreset.Aurora => "aurora",
            ShaderPreset.MeshGradient => "mesh",
            ShaderPreset.Starfield => "starfield",
            ShaderPreset.Waves => "waves",
            ShaderPreset.Plasma => "plasma",
            ShaderPreset.Custom => "custom",
            _ => throw new JsonException("Invalid shader preset.")
        };
        if (shader.Preset == ShaderPreset.Custom)
            data["customCode"] = shader.CustomCode ?? string.Empty;
        else
            data.Remove("customCode");
        data["primaryColor"] = $"#{shader.PrimaryColor.ToUInt32():X8}";
        data["secondaryColor"] = $"#{shader.SecondaryColor.ToUInt32():X8}";
        data["accentColor"] = $"#{shader.AccentColor.ToUInt32():X8}";
        data["speed"] = Validate(shader.Speed, "speed", 0, ShaderElement.MaxSpeed);
        data["scale"] = Validate(shader.Scale, "scale", ShaderElement.MinScale, ShaderElement.MaxScale);
    }

    internal static void Read(ShaderElement shader, JsonObject data) {
        var preset = CorePlugin.Required<string>(data, "preset") switch {
            "aurora" => ShaderPreset.Aurora,
            "mesh" => ShaderPreset.MeshGradient,
            "starfield" => ShaderPreset.Starfield,
            "waves" => ShaderPreset.Waves,
            "plasma" => ShaderPreset.Plasma,
            "custom" => ShaderPreset.Custom,
            _ => throw new JsonException("Invalid shader preset.")
        };
        var customCode = data["customCode"] == null ? ShaderPresets.Aurora : CorePlugin.Required<string>(data, "customCode");
        var primary = BrushState.ReadColor(data, "primaryColor");
        var secondary = BrushState.ReadColor(data, "secondaryColor");
        var accent = BrushState.ReadColor(data, "accentColor");
        var speed = Validate(CorePlugin.Required<double>(data, "speed"), "speed", 0, ShaderElement.MaxSpeed);
        var scale = Validate(CorePlugin.Required<double>(data, "scale"), "scale", ShaderElement.MinScale, ShaderElement.MaxScale);

        shader.Preset = preset;
        shader.CustomCode = customCode;
        shader.PrimaryColor = primary;
        shader.SecondaryColor = secondary;
        shader.AccentColor = accent;
        shader.Speed = speed;
        shader.Scale = scale;
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}
