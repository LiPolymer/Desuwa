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

namespace Desuwa.CorePlugin.Elements.Video;

public sealed partial class VideoElement : Element {
    internal const double MinSpeed = 0.1;
    internal const double MaxSpeed = 4.0;

    internal static readonly ModelField<bool> IsMutedField = new("isMuted", "静音", true, ShowInInspector: false);
    internal static readonly ModelField<double> VolumeField = new("volume", "音量", 0.5, 0, 1, ShowInInspector: false);
    internal static readonly ModelField<double> PlaybackSpeedField = new("playbackSpeed", "播放速度", 1.0,
        MinSpeed, MaxSpeed, ShowInInspector: false);
    internal static readonly ModelField<bool> IsLoopingField = new("isLooping", "循环播放", true, ShowInInspector: false);
    internal static readonly ModelField<bool> DisableAlphaField = new("disableAlpha", "禁用透明通道", false, ShowInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ObservableProperty] public partial string SyncGroup { get; set; } = string.Empty;

    [ObservableProperty] public partial FileReference? Source { get; set; }
    [ObservableProperty] public partial Stretch Stretch { get; set; } = Stretch.UniformToFill;
    [ObservableProperty] public partial BitmapInterpolationMode InterpolationMode { get; set; } = BitmapInterpolationMode.LowQuality;
    [ObservableProperty] public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ObservableProperty] public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;
    [ObservableProperty] public partial bool DisableAlpha { get; set; }
    [ObservableProperty] public partial bool IsMuted { get; set; } = true;
    [ObservableProperty] public partial double Volume { get; set; } = 0.5;
    [ObservableProperty] public partial double PlaybackSpeed { get; set; } = 1.0;
    [ObservableProperty] public partial bool IsLooping { get; set; } = true;

    internal int VideoWidth { get; private set; }
    internal int VideoHeight { get; private set; }
    internal double DurationSeconds { get; private set; }
    internal string? StatusError { get; private set; }
    internal event Action? MetadataChanged;

    internal void SetMetadata(int width, int height, double duration, string? error) {
        if (VideoWidth == width && VideoHeight == height &&
            Math.Abs(DurationSeconds - duration) < 0.01 && StatusError == error)
            return;
        VideoWidth = width;
        VideoHeight = height;
        DurationSeconds = duration;
        StatusError = error;
        MetadataChanged?.Invoke();
    }
}

internal static class VideoState {
    internal static void Write(VideoElement video, JsonObject data) {
        FileReference.Write(data, video.Source, "path");
        data["stretch"] = video.Stretch.ToString();
        data["interpolation"] = MediaInterpolation.Write(video.InterpolationMode);
        data["alignmentX"] = video.AlignmentX.ToString();
        data["alignmentY"] = video.AlignmentY.ToString();
        if (video.SyncGroup.Trim() is { Length: > 0 } group)
            data["syncGroup"] = group;
    }

    internal static void Read(VideoElement video, JsonObject data) {
        var source = FileReference.Read(data, "path");
        var stretch = Choice<Stretch>(data, "stretch");
        var interpolation = MediaInterpolation.Read(data, BitmapInterpolationMode.LowQuality);
        var alignX = Choice<AlignmentX>(data, "alignmentX");
        var alignY = Choice<AlignmentY>(data, "alignmentY");

        var group = data.ContainsKey("syncGroup") ? CorePlugin.Required<string>(data, "syncGroup").Trim() : string.Empty;
        data.Remove("alphaMode");
        data.Remove("syncGroup");
        video.Source = source;
        video.Stretch = stretch;
        video.InterpolationMode = interpolation;
        video.AlignmentX = alignX;
        video.AlignmentY = alignY;
        video.SyncGroup = group;
    }

    static T Choice<T>(JsonObject data, string key) where T : struct, Enum {
        var name = CorePlugin.Required<string>(data, key);
        return Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name
            ? value : throw new JsonException($"Invalid video {key}.");
    }
}
