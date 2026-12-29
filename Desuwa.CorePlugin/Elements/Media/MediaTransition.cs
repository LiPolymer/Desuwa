using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Media;

public enum TransitionKind { None, CrossFade, Slide, Push, ZoomFade }
public enum TransitionDirection { Left, Right, Up, Down }
public enum TransitionEasing { Linear, EaseIn, EaseOut, EaseInOut }

[Model("media-transition")]
public sealed partial class MediaTransition : OwnedModel {
    static readonly PropertyType<TransitionKind> KindType = Properties.Enum<TransitionKind>(
        (TransitionKind.None, "无"), (TransitionKind.CrossFade, "交叉淡化"), (TransitionKind.Slide, "滑动"),
        (TransitionKind.Push, "推移"), (TransitionKind.ZoomFade, "缩放淡化"));
    static readonly PropertyType<TransitionEasing> EasingType = Properties.Enum<TransitionEasing>(
        (TransitionEasing.Linear, "线性"), (TransitionEasing.EaseIn, "缓入"), (TransitionEasing.EaseOut, "缓出"),
        (TransitionEasing.EaseInOut, "缓入缓出"));
    static readonly PropertyType<TransitionDirection> DirectionType = Properties.Enum<TransitionDirection>(
        (TransitionDirection.Left, "向左"), (TransitionDirection.Right, "向右"), (TransitionDirection.Up, "向上"),
        (TransitionDirection.Down, "向下"));

    bool HasTransition => Kind != TransitionKind.None;
    bool HasDirection => Kind is TransitionKind.Slide or TransitionKind.Push;
    bool IsZoomFade => Kind == TransitionKind.ZoomFade;

    [ModelProperty("切换过渡", Type = nameof(KindType))]
    public partial TransitionKind Kind { get; set; }

    [ModelProperty("过渡时长（秒）", Min = 0, Max = 30, Unit = "s", Drivable = true,
        Visible = nameof(HasTransition), Active = nameof(HasTransition))]
    public partial double Duration { get; set; } = .6;

    [ModelProperty("缓动曲线", Type = nameof(EasingType), Visible = nameof(HasTransition))]
    public partial TransitionEasing Easing { get; set; } = TransitionEasing.EaseInOut;

    [ModelProperty("方向", Type = nameof(DirectionType), Visible = nameof(HasDirection))]
    public partial TransitionDirection Direction { get; set; }

    [ModelProperty("起始缩放（倍）", Min = .1, Max = 4, Drivable = true,
        Visible = nameof(IsZoomFade), Active = nameof(IsZoomFade))]
    public partial double Scale { get; set; } = 1.15;

    internal static void Register(PluginBuilder builder) {
        builder.Model<MediaTransition>()
            .Inspector(null, static ui => {
                ui.Field(KindField);
                ui.Field(DurationField);
                ui.Field(EasingField);
                ui.Field(DirectionField);
                ui.Field(ScaleField);
            });
    }
}
