using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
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
    [ObservableProperty] public partial BrushSpec? Fill { get; set; } = CreateDefaultFill();
    [ObservableProperty] public partial BrushSpec? PeakFill { get; set; }

    internal static BrushSpec CreateDefaultFill() => new LinearSpec(
        [
            new ColorStop(0.0, Color.Parse("#FF22D3EE")),
            new ColorStop(0.5, Color.Parse("#FF6366F1")),
            new ColorStop(1.0, Color.Parse("#FFA855F7"))
        ],
        new Point(0, 1),
        new Point(1, 0));
}

internal static class AudioVisualizerState {
    internal static void Write(AudioVisualizerElement element, JsonObject data) {
        data["style"] = element.Style switch {
            VisualizerStyle.Bars => "bars",
            VisualizerStyle.MirrorWave => "mirror-wave",
            VisualizerStyle.Ring => "ring",
            VisualizerStyle.Dots => "dots",
            _ => throw new JsonException("Invalid visualizer style.")
        };
        data["barCount"] = ValidateInt(element.BarCount, "barCount", AudioVisualizerElement.MinBarCount, AudioVisualizerElement.MaxBarCount);
        data["sensitivity"] = ValidateDouble(element.Sensitivity, "sensitivity", AudioVisualizerElement.MinSensitivity, AudioVisualizerElement.MaxSensitivity);
        data["smoothing"] = ValidateDouble(element.Smoothing, "smoothing", AudioVisualizerElement.MinSmoothing, AudioVisualizerElement.MaxSmoothing);
        data["barSpacing"] = ValidateDouble(element.BarSpacing, "barSpacing", AudioVisualizerElement.MinBarSpacing, AudioVisualizerElement.MaxBarSpacing);
        data["cornerRadius"] = ValidateDouble(element.CornerRadius, "cornerRadius", AudioVisualizerElement.MinCornerRadius, AudioVisualizerElement.MaxCornerRadius);
        data["showPeaks"] = element.ShowPeaks;
        data["mirror"] = element.Mirror;
        data["hideWhenSilent"] = element.HideWhenSilent;
        data["ringInnerRadius"] = ValidateDouble(element.RingInnerRadius, "ringInnerRadius", AudioVisualizerElement.MinRingInnerRadius, AudioVisualizerElement.MaxRingInnerRadius);
        data["fill"] = BrushState.Write(element.Fill);
        if (element.PeakFill is { } peakFill)
            data["peakFill"] = BrushState.Write(peakFill);
        else
            data.Remove("peakFill");
    }

    internal static void Read(AudioVisualizerElement element, JsonObject data) {
        var style = CorePlugin.Required<string>(data, "style") switch {
            "bars" => VisualizerStyle.Bars,
            "mirror-wave" => VisualizerStyle.MirrorWave,
            "ring" => VisualizerStyle.Ring,
            "dots" => VisualizerStyle.Dots,
            _ => throw new JsonException("Invalid visualizer style.")
        };
        var barCount = ValidateInt(CorePlugin.Required<int>(data, "barCount"), "barCount", AudioVisualizerElement.MinBarCount, AudioVisualizerElement.MaxBarCount);
        var sensitivity = ValidateDouble(CorePlugin.Required<double>(data, "sensitivity"), "sensitivity", AudioVisualizerElement.MinSensitivity, AudioVisualizerElement.MaxSensitivity);
        var smoothing = ValidateDouble(CorePlugin.Required<double>(data, "smoothing"), "smoothing", AudioVisualizerElement.MinSmoothing, AudioVisualizerElement.MaxSmoothing);
        var barSpacing = ValidateDouble(CorePlugin.Required<double>(data, "barSpacing"), "barSpacing", AudioVisualizerElement.MinBarSpacing, AudioVisualizerElement.MaxBarSpacing);
        var cornerRadius = ValidateDouble(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", AudioVisualizerElement.MinCornerRadius, AudioVisualizerElement.MaxCornerRadius);
        var showPeaks = CorePlugin.Required<bool>(data, "showPeaks");
        var mirror = CorePlugin.Required<bool>(data, "mirror");
        var hideWhenSilent = CorePlugin.Required<bool>(data, "hideWhenSilent");
        var ringInnerRadius = ValidateDouble(CorePlugin.Required<double>(data, "ringInnerRadius"), "ringInnerRadius", AudioVisualizerElement.MinRingInnerRadius, AudioVisualizerElement.MaxRingInnerRadius);

        if (!data.TryGetPropertyValue("fill", out var fillNode))
            throw new JsonException("Missing visualizer fill.");
        var fill = BrushState.Read(fillNode);
        var peakFill = data.TryGetPropertyValue("peakFill", out var peakNode) ? BrushState.Read(peakNode) : null;

        element.Style = style;
        element.BarCount = barCount;
        element.Sensitivity = sensitivity;
        element.Smoothing = smoothing;
        element.BarSpacing = barSpacing;
        element.CornerRadius = cornerRadius;
        element.ShowPeaks = showPeaks;
        element.Mirror = mirror;
        element.HideWhenSilent = hideWhenSilent;
        element.RingInnerRadius = ringInnerRadius;
        element.Fill = fill;
        element.PeakFill = peakFill;
    }

    static int ValidateInt(int value, string field, int min, int max) =>
        value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");

    static double ValidateDouble(double value, string field, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}
