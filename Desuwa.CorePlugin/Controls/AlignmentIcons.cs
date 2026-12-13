using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Controls;

internal static class AlignmentIcons {
    static readonly Geometry HorizontalLeftData = Build(ctx => {
        AddRoundedRect(ctx, 2, 2, 1, 12, 0.5);
        AddHollowRect(ctx, 4.5, 4, 9.5, 3.5, 1, 1);
        AddHollowRect(ctx, 4.5, 8.5, 6.5, 3.5, 1, 1);
    });

    static readonly Geometry HorizontalCenterData = Build(ctx => {
        AddRoundedRect(ctx, 7.5, 2, 1, 2, 0.5);
        AddRoundedRect(ctx, 7.5, 7.5, 1, 1, 0);
        AddRoundedRect(ctx, 7.5, 12, 1, 2, 0.5);
        AddHollowRect(ctx, 2.5, 4, 11, 3.5, 1, 1);
        AddHollowRect(ctx, 4.5, 8.5, 7, 3.5, 1, 1);
    });

    static readonly Geometry HorizontalRightData = Build(ctx => {
        AddRoundedRect(ctx, 13, 2, 1, 12, 0.5);
        AddHollowRect(ctx, 2, 4, 9.5, 3.5, 1, 1);
        AddHollowRect(ctx, 5, 8.5, 6.5, 3.5, 1, 1);
    });

    static readonly Geometry HorizontalStretchData = Build(ctx => {
        AddRoundedRect(ctx, 2, 2, 1, 12, 0.5);
        AddRoundedRect(ctx, 13, 2, 1, 12, 0.5);
        AddHollowRect(ctx, 4.5, 4, 7, 3.5, 1, 1);
        AddHollowRect(ctx, 4.5, 8.5, 7, 3.5, 1, 1);
    });

    static readonly Geometry VerticalTopData = Build(ctx => {
        AddRoundedRect(ctx, 2, 2, 12, 1, 0.5);
        AddHollowRect(ctx, 4, 4.5, 3.5, 9.5, 1, 1);
        AddHollowRect(ctx, 8.5, 4.5, 3.5, 6.5, 1, 1);
    });

    static readonly Geometry VerticalCenterData = Build(ctx => {
        AddRoundedRect(ctx, 2, 7.5, 2, 1, 0.5);
        AddRoundedRect(ctx, 7.5, 7.5, 1, 1, 0);
        AddRoundedRect(ctx, 12, 7.5, 2, 1, 0.5);
        AddHollowRect(ctx, 4, 2.5, 3.5, 11, 1, 1);
        AddHollowRect(ctx, 8.5, 4.5, 3.5, 7, 1, 1);
    });

    static readonly Geometry VerticalBottomData = Build(ctx => {
        AddRoundedRect(ctx, 2, 13, 12, 1, 0.5);
        AddHollowRect(ctx, 4, 2, 3.5, 9.5, 1, 1);
        AddHollowRect(ctx, 8.5, 5, 3.5, 6.5, 1, 1);
    });

    static readonly Geometry VerticalStretchData = Build(ctx => {
        AddRoundedRect(ctx, 2, 2, 12, 1, 0.5);
        AddRoundedRect(ctx, 2, 13, 12, 1, 0.5);
        AddHollowRect(ctx, 4, 4.5, 3.5, 7, 1, 1);
        AddHollowRect(ctx, 8.5, 4.5, 3.5, 7, 1, 1);
    });

    internal static Control HorizontalLeft() => Icon(HorizontalLeftData);
    internal static Control HorizontalCenter() => Icon(HorizontalCenterData);
    internal static Control HorizontalRight() => Icon(HorizontalRightData);
    internal static Control HorizontalStretch() => Icon(HorizontalStretchData);
    internal static Control VerticalTop() => Icon(VerticalTopData);
    internal static Control VerticalCenter() => Icon(VerticalCenterData);
    internal static Control VerticalBottom() => Icon(VerticalBottomData);
    internal static Control VerticalStretch() => Icon(VerticalStretchData);

    static Control Icon(Geometry data) => new FAPathIcon {
        Data = data,
        Width = 16,
        Height = 16,
        Stretch = Stretch.Uniform,
        IsHitTestVisible = false
    };

    static Geometry Build(Action<StreamGeometryContext> draw) {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.SetFillRule(FillRule.EvenOdd);
        draw(ctx);
        return geometry;
    }

    static void AddHollowRect(StreamGeometryContext ctx, double x, double y, double width, double height, double radius, double thickness) {
        AddRoundedRect(ctx, x, y, width, height, radius);
        double ix = x + thickness;
        double iy = y + thickness;
        double iw = width - 2 * thickness;
        double ih = height - 2 * thickness;
        if (iw > 0 && ih > 0)
            AddRoundedRect(ctx, ix, iy, iw, ih, Math.Max(0, radius - thickness * 0.7));
    }

    static void AddRoundedRect(StreamGeometryContext ctx, double x, double y, double width, double height, double radius) {
        double r = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        if (r <= 0.01) {
            ctx.BeginFigure(new Point(x, y), isFilled: true);
            ctx.LineTo(new Point(x + width, y));
            ctx.LineTo(new Point(x + width, y + height));
            ctx.LineTo(new Point(x, y + height));
            ctx.EndFigure(isClosed: true);
            return;
        }

        var corner = new Size(r, r);
        ctx.BeginFigure(new Point(x + r, y), isFilled: true);
        ctx.LineTo(new Point(x + width - r, y));
        ctx.ArcTo(new Point(x + width, y + r), corner, 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x + width, y + height - r));
        ctx.ArcTo(new Point(x + width - r, y + height), corner, 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x + r, y + height));
        ctx.ArcTo(new Point(x, y + height - r), corner, 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x, y + r));
        ctx.ArcTo(new Point(x + r, y), corner, 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: true);
    }
}
