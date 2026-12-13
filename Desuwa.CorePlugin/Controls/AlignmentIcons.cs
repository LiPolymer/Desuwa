using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Desuwa.CorePlugin.Controls;

internal static class AlignmentIcons {
    static readonly IBrush FallbackStroke = new SolidColorBrush(Color.FromArgb(220, 128, 128, 128));

    internal static Control HorizontalLeft() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2.5, 2, 2.5, 14);
        AddBox(canvas, 5, 4, 8.5, 3);
        AddBox(canvas, 5, 9, 5.5, 3);
        return canvas;
    }

    internal static Control HorizontalCenter() {
        var canvas = CreateCanvas();
        AddLine(canvas, 8, 2, 8, 4);
        AddLine(canvas, 8, 7, 8, 9);
        AddLine(canvas, 8, 12, 8, 14);
        AddBox(canvas, 3, 4, 10, 3);
        AddBox(canvas, 5, 9, 6, 3);
        return canvas;
    }

    internal static Control HorizontalRight() {
        var canvas = CreateCanvas();
        AddLine(canvas, 13.5, 2, 13.5, 14);
        AddBox(canvas, 2.5, 4, 8.5, 3);
        AddBox(canvas, 5.5, 9, 5.5, 3);
        return canvas;
    }

    internal static Control HorizontalStretch() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2.5, 2, 2.5, 14);
        AddLine(canvas, 13.5, 2, 13.5, 14);
        AddBox(canvas, 5, 4, 6, 3);
        AddBox(canvas, 5, 9, 6, 3);
        return canvas;
    }

    internal static Control VerticalTop() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2, 2.5, 14, 2.5);
        AddBox(canvas, 4, 5, 3, 8.5);
        AddBox(canvas, 9, 5, 3, 5.5);
        return canvas;
    }

    internal static Control VerticalCenter() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2, 8, 4, 8);
        AddLine(canvas, 7, 8, 9, 8);
        AddLine(canvas, 12, 8, 14, 8);
        AddBox(canvas, 4, 3, 3, 10);
        AddBox(canvas, 9, 5, 3, 6);
        return canvas;
    }

    internal static Control VerticalBottom() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2, 13.5, 14, 13.5);
        AddBox(canvas, 4, 2.5, 3, 8.5);
        AddBox(canvas, 9, 5.5, 3, 5.5);
        return canvas;
    }

    internal static Control VerticalStretch() {
        var canvas = CreateCanvas();
        AddLine(canvas, 2, 2.5, 14, 2.5);
        AddLine(canvas, 2, 13.5, 14, 13.5);
        AddBox(canvas, 4, 5, 3, 6);
        AddBox(canvas, 9, 5, 3, 6);
        return canvas;
    }

    static Canvas CreateCanvas() => new() {
        Width = 16,
        Height = 16,
        IsHitTestVisible = false
    };

    static void AddLine(Canvas canvas, double x1, double y1, double x2, double y2) {
        var line = new Line {
            StartPoint = new Point(x1, y1),
            EndPoint = new Point(x2, y2),
            StrokeThickness = 1.3,
            StrokeLineCap = PenLineCap.Round,
            Stroke = FallbackStroke
        };
        BindStroke(line);
        canvas.Children.Add(line);
    }

    static void AddBox(Canvas canvas, double x, double y, double width, double height) {
        var box = new Rectangle {
            Width = width,
            Height = height,
            RadiusX = 1,
            RadiusY = 1,
            Fill = Brushes.Transparent,
            StrokeThickness = 1.3,
            Stroke = FallbackStroke
        };
        Canvas.SetLeft(box, x);
        Canvas.SetTop(box, y);
        BindStroke(box);
        canvas.Children.Add(box);
    }

    static void BindStroke(Shape shape) =>
        shape.Bind(Shape.StrokeProperty, shape.GetResourceObservable("TextFillColorPrimaryBrush"));
}
