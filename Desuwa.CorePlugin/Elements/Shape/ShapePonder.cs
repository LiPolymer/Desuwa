using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Shape;

internal static class ShapePonder {
    public static Control Create(ShapeElement _, InspectorContext context) =>
        new Ponder<ShapeElement>(() => new ShapeElement())
            .Show(ShapeElement.CornerRadiusField, 0d, "从直角矩形开始。观察四个角。")
            .Show(ShapeElement.CornerRadiusField, 12d, "圆角半径增加到 12 DIP，直边变短。")
            .Try(ShapeElement.CornerRadiusField, radius => radius >= 32,
                "试着把圆角调到 32 DIP 或更大。预览高 64 DIP，两端会变成半圆。")
            .Build("练习 · 从矩形到胶囊", context, shape => new Capsule(shape) { Height = 80 });

    sealed class Capsule(ShapeElement shape) : Control {
        public override void Render(DrawingContext context) {
            double width = Math.Min(160, Bounds.Width);
            double radius = Math.Min(shape.CornerRadius, Math.Min(width, 64) / 2);
            context.DrawRectangle(Brushes.CornflowerBlue, null,
                new Rect((Bounds.Width - width) / 2, 8, width, 64), radius, radius);
        }
    }
}
