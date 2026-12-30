using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.SkiaShader;

public enum ShaderPreset {
    [Display(Name = "流体网格渐变")] MeshGradient,
    [Display(Name = "极光夜幕")] Aurora,
    [Display(Name = "星云迷雾")] Nebula,
    [Display(Name = "水波涟漪")] Ripples,
    [Display(Name = "赛博网格")] CyberGrid,
    [Display(Name = "半调点阵")] Halftone,
    [Display(Name = "自定义 SkSL")] Custom
}

[Element("skia-shader", "着色器底纹", "视觉")]
public sealed partial class SkiaShaderElement : Element, IRuntimeDiagnosticProvider {
    [GeneratedRegex(@"^error:[ \t]*(?:(\d+):[ \t]*(?:(\d+):[ \t]*)?)?([^\r\n]+)", RegexOptions.Multiline)]
    private static partial Regex CompilerError();

    IEnumerable<RuntimeDiagnostic> IRuntimeDiagnosticProvider.GetDiagnostics() {
        if (Preset != ShaderPreset.Custom || CompileError is not { } error) yield break;
        var matches = CompilerError().Matches(error);
        if (matches.Count == 0) {
            yield return new("error", error.Split('\n', 2)[0].TrimEnd(), "sksl", CustomSkslField.Id);
            yield break;
        }
        foreach (Match match in matches) {
            int? line = int.TryParse(match.Groups[1].ValueSpan, out var row) && row > 0 ? row : null;
            int? column = int.TryParse(match.Groups[2].ValueSpan, out var col) && col > 0 ? col : null;
            // Skia normally prints the source line and a caret range below the header.
            if (line != null && column == null) {
                int first = error.IndexOf('\n', match.Index + match.Length);
                int second = first < 0 ? -1 : error.IndexOf('\n', first + 1);
                if (second >= 0) {
                    var marker = error.AsSpan(second + 1);
                    var trimmed = marker.TrimStart(" \t");
                    if (trimmed.StartsWith("^")) column = marker.Length - trimmed.Length + 1;
                }
            }
            yield return new("error", match.Groups[3].Value, "sksl", CustomSkslField.Id, line, column);
        }
    }
    internal const double MinSpeed = 0.0;
    internal const double MaxSpeed = 5.0;
    internal const double MinScale = 0.2;
    internal const double MaxScale = 5.0;
    internal const double MinIntensity = 0.0;
    internal const double MaxIntensity = 1.0;
    internal const double MinComplexity = 0.0;
    internal const double MaxComplexity = 1.0;
    internal const double StaticSpeedThreshold = 0.0001;

    [ModelProperty("preset", "预设效果", ShowInInspector = false)]
    public partial ShaderPreset Preset { get; set; } = ShaderPreset.MeshGradient;
    [ModelProperty("color1", "颜色 1", Drivable = true, ShowInInspector = false)]
    public partial Color Color1 { get; set; } = ShaderPresets.DefaultColor1;
    [ModelProperty("color2", "颜色 2", Drivable = true, ShowInInspector = false)]
    public partial Color Color2 { get; set; } = ShaderPresets.DefaultColor2;
    [ModelProperty("color3", "颜色 3", Drivable = true, ShowInInspector = false)]
    public partial Color Color3 { get; set; } = ShaderPresets.DefaultColor3;
    [ModelProperty("color4", "颜色 4", Drivable = true, ShowInInspector = false)]
    public partial Color Color4 { get; set; } = ShaderPresets.DefaultColor4;
    [ModelProperty("speed", "速度", PropertyKind.Number, Min = MinSpeed, Max = MaxSpeed, Step = 0.1, LargeStep = 1, DragStep = 0.05, Format = "0.##",
        DefaultAmount = 0.5, Drivable = true, ShowInInspector = false)]
    public partial double Speed { get; set; } = 1.0;
    [ModelProperty("scale", "缩放", PropertyKind.Number, Min = MinScale, Max = MaxScale, Step = 0.1, LargeStep = 1, DragStep = 0.05, Format = "0.##",
        DefaultAmount = 0.5, Drivable = true, ShowInInspector = false)]
    public partial double Scale { get; set; } = 1.0;
    [ModelProperty("intensity", "强度", PropertyKind.Ratio, Step = 0.05, DragStep = 0.01, Format = "0", DefaultAmount = 0.2, Drivable = true, ShowInInspector = false)]
    public partial double Intensity { get; set; } = 0.7;
    [ModelProperty("complexity", "复杂度", PropertyKind.Ratio, Step = 0.05, DragStep = 0.01, Format = "0", DefaultAmount = 0.2, Drivable = true, ShowInInspector = false)]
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
