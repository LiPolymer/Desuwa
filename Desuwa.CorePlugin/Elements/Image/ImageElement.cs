using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed partial class ImageElement : Element {
    internal const double MinSpeed = 0.1;
    internal const double MaxSpeed = 5.0;

    [ObservableProperty] public partial string Path { get; set; } = string.Empty;
    [ObservableProperty] public partial Stretch Stretch { get; set; } = Stretch.Uniform;
    [ObservableProperty] public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ObservableProperty] public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;
    [ObservableProperty] public partial BitmapInterpolationMode InterpolationMode { get; set; } = BitmapInterpolationMode.None;
    [ObservableProperty] public partial double PlaybackSpeed { get; set; } = 1.0;
    [ObservableProperty] public partial bool IsPlaying { get; set; } = true;

    public override PresentationActivity Activity {
        get {
            if (!IsPlaying || PlaybackSpeed <= 0)
                return PresentationActivity.Static;
            var extension = System.IO.Path.GetExtension(Path.AsSpan());
            return extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
                ? PresentationActivity.Animated : PresentationActivity.Static;
        }
    }

    internal int FrameCount { get; private set; }
    internal event Action? FrameCountChanged;

    internal void SetFrameCount(int count) {
        if (FrameCount == count)
            return;
        FrameCount = count;
        FrameCountChanged?.Invoke();
    }
}

internal static class ImageState {
    internal static void Write(ImageElement image, JsonObject data) {
        data["path"] = image.Path ?? string.Empty;
        data["stretch"] = image.Stretch.ToString();
        data["alignmentX"] = image.AlignmentX.ToString();
        data["alignmentY"] = image.AlignmentY.ToString();
        data["interpolation"] = ValidateInterpolation(image.InterpolationMode).ToString();
        if (Math.Abs(image.PlaybackSpeed - 1.0) > 0.001)
            data["playbackSpeed"] = ValidateSpeed(image.PlaybackSpeed);
        else
            data.Remove("playbackSpeed");
        if (!image.IsPlaying)
            data["isPlaying"] = false;
        else
            data.Remove("isPlaying");
    }

    internal static void Read(ImageElement image, JsonObject data) {
        var path = CorePlugin.Required<string>(data, "path");
        var stretch = Choice<Stretch>(data, "stretch");
        var alignX = Choice<AlignmentX>(data, "alignmentX");
        var alignY = Choice<AlignmentY>(data, "alignmentY");
        var interpolation = data["interpolation"] == null
            ? BitmapInterpolationMode.None
            : ValidateInterpolation(Choice<BitmapInterpolationMode>(data, "interpolation"));
        var speed = data["playbackSpeed"] == null
            ? 1.0
            : ValidateSpeed(CorePlugin.Required<double>(data, "playbackSpeed"));
        var playing = data["isPlaying"] == null || CorePlugin.Required<bool>(data, "isPlaying");

        image.Path = path;
        image.Stretch = stretch;
        image.AlignmentX = alignX;
        image.AlignmentY = alignY;
        image.InterpolationMode = interpolation;
        image.PlaybackSpeed = speed;
        image.IsPlaying = playing;
    }

    static BitmapInterpolationMode ValidateInterpolation(BitmapInterpolationMode mode) =>
        mode is BitmapInterpolationMode.None or BitmapInterpolationMode.LowQuality
            or BitmapInterpolationMode.MediumQuality or BitmapInterpolationMode.HighQuality
            ? mode
            : throw new JsonException($"Invalid image interpolation mode '{mode}'.");

    static double ValidateSpeed(double value) =>
        value is >= ImageElement.MinSpeed and <= ImageElement.MaxSpeed
            ? value
            : throw new JsonException($"Expected 'playbackSpeed' between {ImageElement.MinSpeed} and {ImageElement.MaxSpeed}.");

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = CorePlugin.Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid image {key}.");
    }
}
