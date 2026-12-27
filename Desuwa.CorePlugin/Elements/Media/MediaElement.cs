using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Media;

internal readonly record struct PlaybackOptions(bool Playing, bool Loop, double Speed, bool Muted, double Volume);

[Element("media", "媒体", "媒体")]
public sealed partial class MediaElement : Element {
    internal const double MinSpeed = 0.1;
    internal const double MaxSpeed = 4.0;

    static readonly PropertyType<ResourceReference?> SourceType = Properties.Resource(MediaFiles.Media);
    static readonly PropertyType<string> SyncGroupType = Properties.Text.WithCoerce(static s => (s ?? string.Empty).Trim());

    internal static readonly ModelField<double> VolumeField = new(
        "volume", "音量", Properties.Ratio, 0.5, drivable: true);

    [Owned]
    public partial MediaTransition Transition { get; }
    internal SequenceControls Slides => field ??= new();
    [ObservableProperty] public partial double Interval { get; set; } = 30;
    [ObservableProperty] public partial bool Shuffle { get; set; }
    bool _drivenCollection;
    internal bool CanSequence => DynamicSource ? _drivenCollection : Source is ResourceCollection;
    internal void SetDrivenCollection(bool value) {
        if (_drivenCollection == value) return;
        _drivenCollection = value;
        NotifyCapabilities();
    }

    public MediaElement() {
        Drivers.Changed += NotifyCapabilities;
    }

    internal static MediaElement FromSource(ResourceReference source) => source is ResourceCollection || MediaFiles.UsesVideo(source)
        ? new() { Source = source, Stretch = Stretch.UniformToFill }
        : new() { Source = source, InterpolationMode = BitmapInterpolationMode.None };

    internal bool DynamicSource => Drivers.Get(SourceField.Id).Count != 0;
    internal bool CanVideo => !CanSequence && (DynamicSource || MediaFiles.UsesVideo(Source));
    internal bool CanAnimate => CanVideo || FrameCount > 1 || FrameCount == 0 && MediaFiles.MayAnimate(Source);
    internal bool CanPlay => CanSequence || CanAnimate;
    internal bool CanAudio => CanVideo && (DynamicSource || HasAudio != false);
    internal bool CanChangeSpeed => !MediaFiles.UsesVideo(Source) || DynamicSource || SyncGroup.Length == 0;
    bool CanEditSpeed => CanAnimate && CanChangeSpeed;
    public override PresentationActivity Activity => CanPlay && (IsPlaying || Drivers.Get(IsPlayingField.Id).Count != 0)
        ? PresentationActivity.Animated : PresentationActivity.Static;

    void NotifyCapabilities() => OnPropertyChanged(nameof(CanPlay));

    [ModelProperty("source", "媒体来源", Type = nameof(SourceType), Drivable = true)]
    public partial ResourceReference? Source { get; set; }
    [ModelProperty("stretch", "缩放模式", Type = "CoreProperties.Stretch")]
    public partial Stretch Stretch { get; set; } = Stretch.Uniform;
    [ModelProperty("interpolation", "插值算法", Type = "CoreProperties.MediaInterpolation")]
    public partial BitmapInterpolationMode InterpolationMode { get; set; } = BitmapInterpolationMode.LowQuality;
    [ModelProperty("alignmentX", "水平对齐", Type = "CoreProperties.AlignmentX")]
    public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ModelProperty("alignmentY", "垂直对齐", Type = "CoreProperties.AlignmentY")]
    public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;
    [ModelProperty("syncGroup", "同步组", Type = nameof(SyncGroupType), ShowInInspector = false, Visible = nameof(CanVideo))]
    public partial string SyncGroup { get; set; } = string.Empty;
    [ModelProperty("isPlaying", "播放", Drivable = true, Visible = nameof(CanPlay))]
    public partial bool IsPlaying { get; set; } = true;
    [ModelProperty("isLooping", "循环播放", Drivable = true, Visible = nameof(CanAnimate))]
    public partial bool IsLooping { get; set; } = true;
    [ModelProperty("playbackSpeed", "播放速度", Min = MinSpeed, Max = MaxSpeed, Drivable = true, Visible = nameof(CanEditSpeed))]
    public partial double PlaybackSpeed { get; set; } = 1.0;
    [ModelProperty("isMuted", "静音", Drivable = true, Visible = nameof(CanAudio))]
    public partial bool IsMuted { get; set; } = true;
    [ObservableProperty] public partial double Volume { get; set; } = 0.5;
    [ModelProperty("disableAlpha", "禁用透明通道", Visible = nameof(CanVideo))]
    public partial bool DisableAlpha { get; set; }

    internal int FrameCount { get; private set; }
    internal bool? HasAudio { get; private set; }

    internal void SetFrameCount(int count) {
        if (FrameCount == count) return;
        FrameCount = count;
        MetadataChanged?.Invoke();
        NotifyCapabilities();
    }

    internal int VideoWidth { get; private set; }
    internal int VideoHeight { get; private set; }
    internal double DurationSeconds { get; private set; }
    internal string? StatusError { get; private set; }
    internal event Action? MetadataChanged;

    internal void SetMetadata(int width, int height, double duration, string? error, bool? hasAudio = null) {
        if (VideoWidth == width && VideoHeight == height && HasAudio == hasAudio &&
            Math.Abs(DurationSeconds - duration) < 0.01 && StatusError == error)
            return;
        VideoWidth = width;
        VideoHeight = height;
        DurationSeconds = duration;
        StatusError = error;
        HasAudio = hasAudio;
        MetadataChanged?.Invoke();
        NotifyCapabilities();
    }
}
