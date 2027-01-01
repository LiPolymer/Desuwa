using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Pattern;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Ponder;
using static Desuwa.CorePlugin.Modifiers.Appearance.TransformModifier;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal static class TransformLesson {
    internal static void Build(PonderBuilder ponder) {
        var root = new ContainerElement { Name = "舞台", Overflow = ContainerOverflow.Clip };
        var free = (FreeArrangement)root.Arrangement;
        var dots = new PatternElement {
            Name = "参考点阵", Kind = PatternKind.Dots, Pitch = 24, WeightPercent = 8,
            Color = Color.FromArgb(72, 128, 128, 128)
        };
        root.Children.Add(dots);
        free.GetPlacement(dots).SetFill();

        var card = new ClockElement { Name = "翻页时钟", Format = "HH:mm" };
        var transform = new TransformModifier { Perspective = 0 };
        card.Modifiers.Add(transform);
        card.Modifiers.Add(new BackgroundModifier { Brush = new SolidSpec(Color.FromRgb(255, 99, 164)), CornerRadius = 18 });
        card.Modifiers.Add(new PaddingModifier { Left = 44, Right = 44, Top = 28, Bottom = 28 });
        card.Modifiers.Add(new TypographyModifier {
            FontSize = 64, FontWeight = FontWeight.Bold, Foreground = new SolidSpec(Color.FromRgb(29, 20, 41))
        });
        root.Children.Add(card);
        var placement = free.GetPlacement(card);
        placement.HorizontalPin = HorizontalPin.Center;
        placement.VerticalPin = VerticalPin.Center;
        placement.OffsetY = -34;

        var hingeTop = PonderAnchor.Element(card, 0, 0);
        var hingeBottom = PonderAnchor.Element(card, 0, 1);
        var hinge = PonderGuide.Draw(c => {
            if (c.Resolve(hingeTop) is not { } a || c.Resolve(hingeBottom) is not { } b) return;
            c.Line(a, b);
            c.Point(a);
            c.Point(b);
            c.Label(a - new Vector(0, 20), $"门轴 · {transform.RotationXY.Y:0}°");
        });

        ponder.Stage(root, new Size(640, 440)).Inspect(transform).Related<HoverTransformModifier>()
            .Section("1. 三根轴", s => s
                .ShowGizmos(transform).FocusField(transform, RotationField)
                .ShowTip("Z 轴 · 平面旋转", "像转动表盘一样旋转，卡片的宽高不变。画布上的圆形手柄控制这根轴。")
                .Animate(transform, RotationField, 0d, -16d, 1).Idle(1.2)
                .Animate(transform, RotationField, -16d, 0d, .6)
                .HideGizmos().FocusField(transform, RotationXYField)
                .ShowTip("X 轴 · 上下翻", "沿水平轴翻动，卡片看起来变矮。")
                .Animate(transform, RotationXYField, default, new Vector(60, 0), 1, label: "绕 X 轴旋转").Idle(1)
                .Animate(transform, RotationXYField, new Vector(60, 0), default, .6)
                .ShowTip("Y 轴 · 左右翻", "沿竖直轴翻动，卡片看起来变窄。留意两条竖边的长度。")
                .Animate(transform, RotationXYField, default, new Vector(0, 48), 1, label: "绕 Y 轴旋转").Idle(1.5))
            .Section("2. 近大远小", s => s
                .FocusField(transform, PerspectiveField)
                .ShowTip("保持角度，只改透视", "从 0% 开始，两条竖边一样长。逐渐加强透视，靠近你的那条边会变长。")
                .Idle(1).Animate(transform, PerspectiveField, 0d, 1d, 2).Idle(1)
                .Animate(transform, PerspectiveField, 1d, .65, .8).Idle(.6))
            .Section("3. 门轴", s => s
                .Animate(transform, RotationXYField, new Vector(0, 48), default, .7)
                .FocusField(transform, OriginField)
                .ShowTip("把中心移到左边缘", "将中心 X 设成 0%，再转动 Y 轴。左边缘始终留在原地，就像门的铰链。")
                .Set(transform, OriginField, new Vector(0, .5)).Show(hinge).Idle(1.2)
                .FocusField(transform, RotationXYField)
                .Animate(transform, RotationXYField, default, new Vector(0, 65), 1.6, PonderEasing.CubicInOut).Idle(1)
                .Animate(transform, RotationXYField, new Vector(0, 65), new Vector(0, 25), 1).Idle(.6))
            .Section("4. 试一试", s => s.HideTip().FocusField(transform, RotationXYField, "将 Y 调到 45°")
                .AllowInteractionUntil(() => Math.Abs(transform.RotationXY.Y - 45) <= 1,
                    "调节「旋转 XY」的 Y 分量，让卡片绕门轴转到 45°。", PonderInteractionScope.InspectorOnly));
    }
}
