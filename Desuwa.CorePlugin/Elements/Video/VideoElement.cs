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

    internal static readonly ModelField<ResourceReference?> SourceField = new(
        "source", "视频来源", Properties.Resource(MediaFiles.VideoSlot), null, drivable: true);
    internal static readonly ModelField<Stretch> StretchField = new(
        "stretch", "缩放模式", CoreProperties.Stretch, Stretch.UniformToFill);
    internal static readonly ModelField<BitmapInterpolationMode> InterpolationField = new(
        "interpolation", "插值算法", CoreProperties.MediaInterpolation, BitmapInterpolationMode.LowQuality);
    internal static readonly ModelField<AlignmentX> AlignmentXField = new(
        "alignmentX", "水平对齐", CoreProperties.AlignmentX, AlignmentX.Center);
    internal static readonly ModelField<AlignmentY> AlignmentYField = new(
        "alignmentY", "垂直对齐", CoreProperties.AlignmentY, AlignmentY.Center);
    internal static readonly ModelField<string> SyncGroupField = new(
        "syncGroup", "同步组", Properties.Text.WithCoerce(static s => (s ?? string.Empty).Trim()), string.Empty,
        showInInspector: false);
    internal static readonly ModelField<bool> IsMutedField = new(
        "isMuted", "静音", Properties.Boolean, true);
    internal static readonly ModelField<double> VolumeField = new(
        "volume", "音量", Properties.Ratio, 0.5);
    internal static readonly ModelField<double> PlaybackSpeedField = new(
        "playbackSpeed", "播放速度", Properties.Number.WithRange(MinSpeed, MaxSpeed), 1.0);
    internal static readonly ModelField<bool> IsLoopingField = new(
        "isLooping", "循环播放", Properties.Boolean, true);
    internal static readonly ModelField<bool> DisableAlphaField = new(
        "disableAlpha", "禁用透明通道", Properties.Boolean, false);

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ObservableProperty] public partial string SyncGroup { get; set; } = string.Empty;

    [ObservableProperty] public partial ResourceReference? Source { get; set; }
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
