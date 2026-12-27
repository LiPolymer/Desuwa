using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Media;

public enum TransitionKind { None, CrossFade, Slide, Push, ZoomFade }
public enum TransitionDirection { Left, Right, Up, Down }
public enum TransitionEasing { Linear, EaseIn, EaseOut, EaseInOut }

public sealed partial class MediaTransition : OwnedModel {
    public MediaTransition() { }
    internal MediaTransition(MediaElement owner) => AttachTo(owner);

    [ObservableProperty] public partial TransitionKind Kind { get; set; }
    [ObservableProperty] public partial double Duration { get; set; } = .6;
    [ObservableProperty] public partial TransitionEasing Easing { get; set; } = TransitionEasing.EaseInOut;
    [ObservableProperty] public partial TransitionDirection Direction { get; set; }
    [ObservableProperty] public partial double Scale { get; set; } = 1.15;

    internal static readonly ModelField<TransitionKind> KindField = new("kind", "切换过渡", Properties.Enum<TransitionKind>(
        (TransitionKind.None, "无"), (TransitionKind.CrossFade, "交叉淡化"), (TransitionKind.Slide, "滑动"),
        (TransitionKind.Push, "推移"), (TransitionKind.ZoomFade, "缩放淡化")), TransitionKind.None);
    internal static readonly ModelField<double> DurationField = new("duration", "过渡时长（秒）",
        Properties.Number.WithRange(0, 30).WithUnit("s"), .6, drivable: true);
    static readonly ModelField<TransitionEasing> EasingField = new("easing", "缓动曲线", Properties.Enum<TransitionEasing>(
        (TransitionEasing.Linear, "线性"), (TransitionEasing.EaseIn, "缓入"), (TransitionEasing.EaseOut, "缓出"),
        (TransitionEasing.EaseInOut, "缓入缓出")), TransitionEasing.EaseInOut);
    static readonly ModelField<TransitionDirection> DirectionField = new("direction", "方向", Properties.Enum<TransitionDirection>(
        (TransitionDirection.Left, "向左"), (TransitionDirection.Right, "向右"), (TransitionDirection.Up, "向上"),
        (TransitionDirection.Down, "向下")), TransitionDirection.Left);
    internal static readonly ModelField<double> ScaleField = new("scale", "起始缩放（倍）",
        Properties.Number.WithRange(.1, 4), 1.15, drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.Model<MediaTransition>("media-transition")
            .Field(KindField, static t => t.Kind, static (t, v) => t.Kind = v)
            .Field(DurationField, static t => t.Duration, static (t, v) => t.Duration = v,
                visible: static t => t.Kind != TransitionKind.None, active: static t => t.Kind != TransitionKind.None)
            .Field(EasingField, static t => t.Easing, static (t, v) => t.Easing = v,
                visible: static t => t.Kind != TransitionKind.None)
            .Field(DirectionField, static t => t.Direction, static (t, v) => t.Direction = v,
                visible: static t => t.Kind is TransitionKind.Slide or TransitionKind.Push)
            .Field(ScaleField, static t => t.Scale, static (t, v) => t.Scale = v,
                visible: static t => t.Kind == TransitionKind.ZoomFade, active: static t => t.Kind == TransitionKind.ZoomFade)
            .Inspector(null, static ui => {
                ui.Field(KindField);
                ui.Field(DurationField);
                ui.Field(EasingField);
                ui.Field(DirectionField);
                ui.Field(ScaleField);
            });
    }
}
