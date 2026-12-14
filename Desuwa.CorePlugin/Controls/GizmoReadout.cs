using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Controls;

internal sealed class GizmoReadout : Border {
    const double ScreenMargin = 8;
    const double HandleOutsetBase = 5;
    const double HandleClearance = 18;
    static readonly BoxShadows PillShadow = new(new BoxShadow {
        Blur = 10, OffsetY = 2, Color = Color.FromArgb(48, 0, 0, 0)
    });

    readonly TextBlock _text = new() {
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    readonly double _minGripSpread;

    internal GizmoReadout(GizmoContext context, IBrush accent, double minGripSpread = 0) {
        _minGripSpread = minGripSpread;
        IsVisible = false;
        IsHitTestVisible = false;
        ZIndex = 100;
        Height = 28;
        MinWidth = 96;
        Padding = new Thickness(10, 0);
        CornerRadius = new CornerRadius(5);
        BorderThickness = new Thickness(1);
        BoxShadow = PillShadow;
        Background = Brush(context, "SolidBackgroundFillColorBaseBrush", Brushes.White);
        BorderBrush = accent;
        _text.Foreground = Brush(context, "TextFillColorPrimaryBrush", Brushes.Black);
        Child = _text;
    }

    static IBrush Brush(GizmoContext context, string key, IBrush fallback) =>
        context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    internal void Show(string text, Rect? avoidOverlayBounds, Point pointer, Size overlaySize, bool preferBelow = false) {
        _text.Text = text;
        Measure(Size.Infinity);
        double pillW = Math.Max(MinWidth, DesiredSize.Width);
        double pillH = Height;
        double maxLeft = Math.Max(ScreenMargin, overlaySize.Width - pillW - ScreenMargin);
        double maxTop = Math.Max(ScreenMargin, overlaySize.Height - pillH - ScreenMargin);

        double left;
        double top;
        if (avoidOverlayBounds is not { } bounds) {
            left = Math.Clamp(pointer.X - pillW / 2, ScreenMargin, maxLeft);
            double preferredTop = pointer.Y > pillH + 20 ? pointer.Y - pillH - 20 : pointer.Y + 20;
            top = Math.Clamp(preferredTop, ScreenMargin, maxTop);
        } else {
            // Leave generous clearance outside both the element edges and any opposing resize pills.
            double outsetX = Math.Max(HandleOutsetBase, _minGripSpread + HandleOutsetBase - bounds.Width / 2);
            double outsetY = Math.Max(HandleOutsetBase, _minGripSpread + HandleOutsetBase - bounds.Height / 2);
            double clearX = outsetX + HandleClearance;
            double clearY = outsetY + HandleClearance;

            left = Math.Clamp(pointer.X - pillW / 2, ScreenMargin, maxLeft);
            double topAbove = bounds.Top - clearY - pillH;
            double topBelow = bounds.Bottom + clearY;
            bool canAbove = topAbove >= ScreenMargin;
            bool canBelow = topBelow <= maxTop;

            if (preferBelow && canBelow) {
                top = topBelow;
            } else if (canAbove) {
                top = topAbove;
            } else if (canBelow) {
                top = topBelow;
            } else if (bounds.Right + clearX <= maxLeft) {
                left = bounds.Right + clearX;
                top = Math.Clamp(pointer.Y - pillH / 2, ScreenMargin, maxTop);
            } else if (bounds.Left - clearX - pillW >= ScreenMargin) {
                left = bounds.Left - clearX - pillW;
                top = Math.Clamp(pointer.Y - pillH / 2, ScreenMargin, maxTop);
            } else {
                // Element fills the viewport: inset safely inside so edge/corner handles remain clear.
                double innerMinX = Math.Clamp(bounds.Left + clearX, ScreenMargin, maxLeft);
                double innerMaxX = Math.Clamp(bounds.Right - clearX - pillW, innerMinX, maxLeft);
                double innerMinY = Math.Clamp(bounds.Top + clearY, ScreenMargin, maxTop);
                double innerMaxY = Math.Clamp(bounds.Bottom - clearY - pillH, innerMinY, maxTop);
                left = Math.Clamp(pointer.X - pillW / 2, innerMinX, innerMaxX);
                double preferredInnerY = pointer.Y - pillH - 20;
                if (preferredInnerY < innerMinY)
                    preferredInnerY = pointer.Y + 20;
                top = Math.Clamp(preferredInnerY, innerMinY, innerMaxY);
            }
        }

        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
        IsVisible = true;
    }

    internal void Hide() => IsVisible = false;
}
