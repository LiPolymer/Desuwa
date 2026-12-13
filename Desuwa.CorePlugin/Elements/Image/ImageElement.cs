using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed partial class ImageElement : Element {
    [ObservableProperty] public partial string Path { get; set; } = string.Empty;
    [ObservableProperty] public partial Stretch Stretch { get; set; } = Stretch.Uniform;
    [ObservableProperty] public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ObservableProperty] public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;
}

internal static class ImageState {
    internal static void Write(ImageElement image, JsonObject data) {
        data["path"] = image.Path ?? string.Empty;
        data["stretch"] = image.Stretch.ToString();
        data["alignmentX"] = image.AlignmentX.ToString();
        data["alignmentY"] = image.AlignmentY.ToString();
    }

    internal static void Read(ImageElement image, JsonObject data) {
        var path = CorePlugin.Required<string>(data, "path");
        var stretch = Choice<Stretch>(data, "stretch");
        var alignX = Choice<AlignmentX>(data, "alignmentX");
        var alignY = Choice<AlignmentY>(data, "alignmentY");

        image.Path = path;
        image.Stretch = stretch;
        image.AlignmentX = alignX;
        image.AlignmentY = alignY;
    }

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = CorePlugin.Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid image {key}.");
    }
}
