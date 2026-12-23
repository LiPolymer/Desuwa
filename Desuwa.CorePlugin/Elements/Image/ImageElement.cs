using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed partial class ImageElement : Element {
    internal const double MinSpeed = 0.1;
    internal const double MaxSpeed = 5.0;

    // Playback controls affect the shared scene timeline, not individual presentation hosts.
    internal static readonly ModelField<bool> IsPlayingField = new("isPlaying", "播放动图", true, ShowInInspector: false);
    internal static readonly ModelField<double> PlaybackSpeedField = new("playbackSpeed", "播放速度", 1.0,
        MinSpeed, MaxSpeed, ShowInInspector: false);

    [ObservableProperty] public partial FileReference? Source { get; set; }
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
            var extension = Source?.FileExtension;
            return string.Equals(extension, ".gif", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase)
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
        FileReference.Write(data, image.Source, "path");
        data["stretch"] = image.Stretch.ToString();
        data["alignmentX"] = image.AlignmentX.ToString();
        data["alignmentY"] = image.AlignmentY.ToString();
        data["interpolation"] = MediaInterpolation.Write(image.InterpolationMode);
    }

    internal static void Read(ImageElement image, JsonObject data) {
        var source = FileReference.Read(data, "path");
        var stretch = Choice<Stretch>(data, "stretch");
        var alignX = Choice<AlignmentX>(data, "alignmentX");
        var alignY = Choice<AlignmentY>(data, "alignmentY");
        var interpolation = MediaInterpolation.Read(data, BitmapInterpolationMode.None);

        image.Source = source;
        image.Stretch = stretch;
        image.AlignmentX = alignX;
        image.AlignmentY = alignY;
        image.InterpolationMode = interpolation;
    }

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = CorePlugin.Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid image {key}.");
    }
}
