using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Slideshow;

public sealed partial class SlideshowElement : Element {
    internal const int MinIntervalSeconds = 3;
    internal const int MaxIntervalSeconds = 86_400;
    internal const int MaxTransitionMs = 5_000;

    internal static readonly ModelField<ResourceCollection?> SourceField = new(
        "source", "图片集合", Properties.Collection(MediaFiles.Image), null);
    internal static readonly ModelField<int> IntervalSecondsField = new(
        "intervalSeconds", "切换间隔（秒）",
        Properties.Integer.WithRange(MinIntervalSeconds, MaxIntervalSeconds).WithUnit("s"), 30);
    internal static readonly ModelField<int> TransitionMsField = new(
        "transitionMs", "过渡时长（毫秒）",
        Properties.Integer.WithRange(0, MaxTransitionMs).WithUnit("ms"), 1200);
    internal static readonly ModelField<bool> ShuffleField = new(
        "shuffle", "随机播放", Properties.Boolean, false);
    internal static readonly ModelField<Stretch> StretchField = new(
        "stretch", "缩放模式", CoreProperties.Stretch, Stretch.UniformToFill);
    internal static readonly ModelField<AlignmentX> AlignmentXField = new(
        "alignmentX", "水平对齐", CoreProperties.AlignmentX, AlignmentX.Center);
    internal static readonly ModelField<AlignmentY> AlignmentYField = new(
        "alignmentY", "垂直对齐", CoreProperties.AlignmentY, AlignmentY.Center);

    public override PresentationActivity Activity => PresentationActivity.Animated;

    [ObservableProperty] public partial ResourceCollection? Source { get; set; }
    [ObservableProperty] public partial int IntervalSeconds { get; set; } = 30;
    [ObservableProperty] public partial int TransitionMs { get; set; } = 1200;
    [ObservableProperty] public partial bool Shuffle { get; set; }
    [ObservableProperty] public partial Stretch Stretch { get; set; } = Stretch.UniformToFill;
    [ObservableProperty] public partial AlignmentX AlignmentX { get; set; } = AlignmentX.Center;
    [ObservableProperty] public partial AlignmentY AlignmentY { get; set; } = AlignmentY.Center;

    internal event Action? SkipRequested;
    internal void RequestNext() => SkipRequested?.Invoke();
}
