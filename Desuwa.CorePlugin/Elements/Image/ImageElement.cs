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

    internal static readonly ModelField<ResourceReference?> SourceField = new(
        "source", "图片来源", Properties.Resource(MediaFiles.ImageSlot), null, drivable: true);
    internal static readonly ModelField<Stretch> StretchField = new(
        "stretch", "缩放模式", CoreProperties.Stretch, Stretch.Uniform);
    internal static readonly ModelField<AlignmentX> AlignmentXField = new(
        "alignmentX", "水平对齐", CoreProperties.AlignmentX, AlignmentX.Center);
    internal static readonly ModelField<AlignmentY> AlignmentYField = new(
        "alignmentY", "垂直对齐", CoreProperties.AlignmentY, AlignmentY.Center);
    internal static readonly ModelField<BitmapInterpolationMode> InterpolationField = new(
        "interpolation", "插值算法", CoreProperties.MediaInterpolation, BitmapInterpolationMode.None);

    // Playback controls affect the shared scene timeline, not individual presentation hosts.
    internal static readonly ModelField<bool> IsPlayingField = new(
        "isPlaying", "播放动图", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<double> PlaybackSpeedField = new(
        "playbackSpeed", "播放速度", Properties.Number.WithRange(MinSpeed, MaxSpeed), 1.0, showInInspector: false);

    [ObservableProperty] public partial ResourceReference? Source { get; set; }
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
            if (FrameCount > 1) return PresentationActivity.Animated;
            var extension = (Source as FileReference)?.FileExtension;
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
