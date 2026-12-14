using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;

namespace Desuwa.CorePlugin.Sources.Media;

internal static class MediaInterpolation {
    internal static readonly BitmapInterpolationMode[] Modes = [
        BitmapInterpolationMode.None, BitmapInterpolationMode.LowQuality,
        BitmapInterpolationMode.MediumQuality, BitmapInterpolationMode.HighQuality
    ];
    static readonly string[] Labels = ["邻近（像素锐利）", "低质量（双线性）", "中等", "高质量（平滑）"];

    internal static ComboBox CreatePicker() {
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = Labels };
        AutomationProperties.SetName(picker, "插值算法");
        return picker;
    }

    internal static string Write(BitmapInterpolationMode mode) => Array.IndexOf(Modes, mode) >= 0
        ? mode.ToString() : throw new JsonException($"Invalid interpolation mode '{mode}'.");

    internal static BitmapInterpolationMode Read(JsonObject data, BitmapInterpolationMode fallback) {
        if (data["interpolation"] == null)
            return fallback;
        var name = CorePlugin.Required<string>(data, "interpolation");
        foreach (var mode in Modes)
            if (Enum.GetName(mode) == name)
                return mode;
        throw new JsonException($"Invalid interpolation mode '{name}'.");
    }
}
