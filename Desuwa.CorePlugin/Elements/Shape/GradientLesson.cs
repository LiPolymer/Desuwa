using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;

namespace Desuwa.CorePlugin.Elements.Shape;

internal static class GradientLesson {
    internal static void Build(PonderBuilder p) {
        var root = new ContainerElement { Name = "渐变实验室", Overflow = ContainerOverflow.Clip };
        var violet = Color.FromRgb(82, 59, 214);
        var coral = Color.FromRgb(255, 110, 108);
        var tile = new ShapeElement { Name = "流光", CornerRadius = 32, Fill = new SolidSpec(violet) };
        root.Children.Add(tile);
        ((FreeArrangement)root.Arrangement).GetPlacement(tile).SetFill(56);
        var fill = tile.FillModel;
        var brush = p.Tool("填充 · 画刷", fill, size: new Size(380, 600));
        var stack = p.Tool("终点 · 驱动工作台", brush, fill, "end");
        var stops = PonderAnchor.Tool(brush, "stops");
        var output = PonderAnchor.Tool(stack, "output");
        var start = new Point(.14, .5);
        var end = new Point(.86, .5);
        var destination = PonderAnchor.Element(tile, .86, .18);
        var pointerHint = PonderGuide.Draw(c => {
            if (c.Resolve(destination) is not { } point) return;
            c.Outline(new Rect(point.X - 14, point.Y - 14, 28, 28), cornerRadius: 14);
            c.Arrow(point + new Vector(-46, -16), point + new Vector(-17, -5));
            c.Label(point + new Vector(-78, -20), "终点");
        });
        var track = new StopGuide(fill, PonderAnchor.Element(tile, .1, .85), PonderAnchor.Element(tile, .9, .85));
        var midpoint = PonderAnchor.Guide(track, "handle");

        void Gradient() => tile.Fill = new LinearSpec([new(0, violet), new(1, coral)], start, end);
        void AddMiddle() => tile.Fill = new LinearSpec([new(0, violet), new(.5, Color.FromRgb(255, 85, 175)), new(1, coral)], start, end);
        void Follow() {
            fill.Start = new Vector(.14, .82);
            var scale = p.Create<ScaleDriver>();
            scale.Factor = .32;
            var center = p.Create<VectorDriver>();
            center.Mode = "add";
            center.Value = new Vector(.65, .45);
            var smooth = p.Create<SmoothDriver<Vector>>();
            smooth.Time = .24;
            fill.Drivers.For("end").Operations = [p.Create<PointerDriver>(), scale, center, smooth];
        }

        p.Stage(root, new Size(560, 410)).Inspect(tile)
            .Section("1. 画刷", s => s.ShowGizmos(tile)
                .ShowTip("从一块纯色开始", "图形上的小手柄可以调整圆角。接下来打开填充画刷，改用线性渐变。")
                .Animate(tile, ShapeElement.CornerRadiusField, 32, 72, 1.2).Idle(.8)
                .HideGizmos().Do(Gradient).Show(brush).Focus(stops, "点击色带添加色标").MovePointer(stops)
                .ShowTip("在两种颜色之间加一站", "色带上每个标记都存着颜色和位置。点击中间的空白，就能插入一个色标。")
                .Idle(2).LeavePointer()
                .AllowInteractionUntil(() => fill.IsGradient && fill.Stops.Items.Count > 2,
                    "在画刷的色带中加一个色标。下一步用粉色示范。", PonderInteractionScope.Fixtures))
            .Section("2. 方向", s => s.ClearFocus().Do(AddMiddle).ShowGizmos(fill).Show(pointerHint)
                .ShowTip("起点与终点", "拖动渐变线的右端，色带会跟着旋转。带颜色的小圆点能移动各自的色标。")
                .MovePointer(PonderAnchor.Element(tile, end.X, end.Y), .25).MovePointer(destination, .8).Idle(1)
                .AllowInteractionUntil(() => fill.End.Y < .32 && fill.End.X > .6,
                    "把右端手柄拖到右上角的标记附近，再松开。", PonderInteractionScope.Gizmos))
            .Section("3. 色彩分布", s => s.Hide(pointerHint).HideGizmos().Hide(brush).Show(track)
                .ShowTip("让紫色多占一点", "移动中间的粉色色标，可以改变三种颜色占据的范围。下方是一把练习用的标尺。")
                .Focus(midpoint, "向右拖到 70% 以外").MovePointer(midpoint).Idle(1.6)
                .AllowInteractionUntil(() => fill.Stops.Items[1].Offset >= .7,
                    "拖动标尺上的圆点，把粉色色标移到 70% 以右。", PonderInteractionScope.Guides))
            .Section("4. 跟随鼠标", s => s.ClearFocus().Hide(track).Do(() => { fill.Stops.Items[1].Offset = .7; Follow(); })
                .Show(stack).Focus(output, "观察渐变终点的实时输出").ShowTip("让终点动起来", "鼠标提供方向，数乘控制幅度，叠加偏移后再平滑。观察实时输出与渐变的变化。")
                .MovePointer(new Point(.1, .1), .6).MovePointer(new Point(.9, .85), 1.8).Idle(.6).ClearFocus()
                .AllowInteraction(12, "在左侧移动鼠标，或展开「数乘」调整幅度。可点「多玩会儿」暂停倒计时。",
                    PonderInteractionScope.StageOnly | PonderInteractionScope.Fixtures))
            .Section("5. 自己配色", s => s.Hide(stack).Show(brush).Focus(stops, "选中第一个色标")
                .AllowInteractionUntil(() => fill.IsGradient && fill.Stops.Items.Count >= 2 && fill.Stops.Items[0].Color != violet,
                    "选中第一个色标，换一个颜色。完成后可以继续调整渐变。", PonderInteractionScope.Fixtures));
    }

    sealed class StopGuide(BrushModel fill, PonderAnchor left, PonderAnchor right) : PonderGuide {
        public override Point? Anchor(PonderGuideContext c, string key) => key == "handle" &&
            c.Resolve(left) is { } a && c.Resolve(right) is { } b
            ? a + (b - a) * fill.Stops.Items[1].Offset : null;

        public override void Render(PonderGuideContext c) {
            if (c.Resolve(left) is not { } a || c.Resolve(right) is not { } b || Anchor(c, "handle") is not { } point) return;
            c.Line(a, b);
            c.Point(a, 3);
            c.Point(b, 3);
            c.Point(point, 9, Brushes.White);
            c.Label(point - new Vector(0, 28), $"{fill.Stops.Items[1].Offset:P0}");
        }

        public override bool HitTest(PonderGuideContext c, Point position) =>
            Anchor(c, "handle") is { } point && Point.Distance(point, position) <= 14;

        public override IGizmoGesture? BeginGesture(PonderGuideContext c, GizmoPointer pointer) =>
            c.Resolve(left) is { } a && c.Resolve(right) is { } b && b.X > a.X
                ? new Slide(fill.Stops.Items[1], a.X, b.X - a.X) : null;

        sealed class Slide(BrushStopModel stop, double left, double width) : IGizmoGesture {
            readonly double _initial = stop.Offset;
            public void Update(GizmoPointer pointer) => stop.Offset = Math.Clamp((pointer.Position.X - left) / width, .02, .98);
            public void Complete(GizmoPointer pointer) => Update(pointer);
            public void Cancel() => stop.Offset = _initial;
        }
    }
}
