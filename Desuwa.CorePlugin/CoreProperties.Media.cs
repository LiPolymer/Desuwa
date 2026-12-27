using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin;

public static partial class CoreProperties {
    public static PropertyType<Stretch> Stretch { get; } = Properties.Enum(
        (Avalonia.Media.Stretch.None, "原始大小"),
        (Avalonia.Media.Stretch.Fill, "拉伸填满"),
        (Avalonia.Media.Stretch.Uniform, "等比适应"),
        (Avalonia.Media.Stretch.UniformToFill, "等比填满"));

    public static PropertyType<AlignmentX> AlignmentX { get; } = Properties.Enum(
        (Avalonia.Media.AlignmentX.Left, "左对齐"),
        (Avalonia.Media.AlignmentX.Center, "居中"),
        (Avalonia.Media.AlignmentX.Right, "右对齐"));

    public static PropertyType<AlignmentY> AlignmentY { get; } = Properties.Enum(
        (Avalonia.Media.AlignmentY.Top, "顶部对齐"),
        (Avalonia.Media.AlignmentY.Center, "居中"),
        (Avalonia.Media.AlignmentY.Bottom, "底部对齐"));

    public static PropertyType<TextAlignment> TextAlignment { get; } = Properties.Enum(
        (Avalonia.Media.TextAlignment.Left, "左对齐"),
        (Avalonia.Media.TextAlignment.Center, "居中"),
        (Avalonia.Media.TextAlignment.Right, "右对齐"),
        (Avalonia.Media.TextAlignment.Justify, "两端对齐"));

    public static PropertyType<BitmapInterpolationMode> MediaInterpolation { get; } = Properties.Custom(
        new PropertyCodec<BitmapInterpolationMode>(
            static mode => mode switch {
                BitmapInterpolationMode.None => JsonValue.Create("none"),
                BitmapInterpolationMode.LowQuality => JsonValue.Create("lowQuality"),
                BitmapInterpolationMode.MediumQuality => JsonValue.Create("mediumQuality"),
                BitmapInterpolationMode.HighQuality => JsonValue.Create("highQuality"),
                _ => throw new JsonException($"Invalid interpolation mode '{mode}'.")
            },
            static node => node is JsonValue jv && jv.TryGetValue<string>(out var name) ? name switch {
                "none" => BitmapInterpolationMode.None,
                "lowQuality" => BitmapInterpolationMode.LowQuality,
                "mediumQuality" => BitmapInterpolationMode.MediumQuality,
                "highQuality" => BitmapInterpolationMode.HighQuality,
                _ => throw new JsonException($"Invalid interpolation mode '{name}'.")
            } : throw new JsonException("Expected interpolation mode string.")),
        hints: new PropertyHints(Choice: new ChoiceHints([
            new FieldChoice("none", "邻近（像素锐利）"),
            new FieldChoice("lowQuality", "低质量（双线性）"),
            new FieldChoice("mediumQuality", "中等"),
            new FieldChoice("highQuality", "高质量（平滑）")
        ])),
        validator: static mode => mode is BitmapInterpolationMode.None or BitmapInterpolationMode.LowQuality
            or BitmapInterpolationMode.MediumQuality or BitmapInterpolationMode.HighQuality);
}
