using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Desuwa.Framework.Editing;

public static class FloatingTool {
    public static void ShowBeside(this Window tool, Window owner, bool fallbackBottomLeft = false) {
        var previous = owner.FocusManager?.GetFocusedElement() as Control;
        var theme = tool.Bind(Window.RequestedThemeVariantProperty, owner.GetObservable(Window.ActualThemeVariantProperty));
        tool.Topmost = owner.Topmost;
        var screen = owner.Screens.ScreenFromWindow(owner);
        if (screen != null)
            PlaceBeside(tool, owner, screen.WorkingArea, screen.Scaling, fallbackBottomLeft);
        else
            tool.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        tool.Show(owner);
        // Following uses the user's resting position, independent of a transient slide.
        PixelPoint RevealOffset() => tool is FloatingToolWindow floating ? floating.RevealOffset : default;
        if (screen != null && tool.SizeToContent == SizeToContent.Height) {
            var actual = tool.ClientSize.Height > 0 ? tool.ClientSize : tool.Bounds.Size;
            tool.Position = Clamp(tool.Position - RevealOffset(), PixelSize.FromSize(actual, screen.Scaling), screen.WorkingArea) + RevealOffset();
        }

        var offset = Offset(tool.Position);
        var lastOwnerScale = owner.RenderScaling;
        bool following = false;
        owner.PositionChanged += Follow;
        tool.PositionChanged += RememberOffset;
        tool.Closed += (_, _) => {
            owner.PositionChanged -= Follow;
            tool.PositionChanged -= RememberOffset;
            theme.Dispose();
            // Wait for native activation. Never replace focus picked in another control or window.
            if (previous != null)
                Dispatcher.UIThread.Post(() => {
                    if (owner.IsActive && owner.FocusManager?.GetFocusedElement() == null &&
                        previous.IsEffectivelyVisible && TopLevel.GetTopLevel(previous) == owner)
                        previous.Focus();
                }, DispatcherPriority.Input);
        };

        Point Offset(PixelPoint position) {
            var scale = owner.Screens.ScreenFromWindow(owner)?.Scaling ?? owner.RenderScaling;
            var delta = position - RevealOffset() - owner.Position;
            return new Point(delta.X / scale, delta.Y / scale);
        }

        void RememberOffset(object? sender, PixelPointEventArgs e) {
            // Clamping at a screen edge must not overwrite the user's preferred offset.
            if (!following && tool.IsVisible)
                offset = Offset(e.Point);
        }

        void Follow(object? sender, PixelPointEventArgs e) {
            if (!tool.IsVisible)
                return;
            var scale = owner.Screens.ScreenFromWindow(owner)?.Scaling ?? owner.RenderScaling;
            if (Math.Abs(scale - lastOwnerScale) > 0.001)
                lastOwnerScale = scale;
            var target = new PixelPoint(e.Point.X + (int)Math.Round(offset.X * scale),
                e.Point.Y + (int)Math.Round(offset.Y * scale));
            var toolScale = tool.RenderScaling > 0 ? tool.RenderScaling : scale;
            var size = PixelSize.FromSize(tool.ClientSize, toolScale);
            var display = owner.Screens.ScreenFromBounds(new PixelRect(target, size)) ?? owner.Screens.ScreenFromWindow(owner);
            if (display != null) {
                size = PixelSize.FromSize(tool.ClientSize, display.Scaling);
                var bounds = new PixelRect(target, size);
                if (display.Bounds.Contains(bounds) || !SpansScreens(owner.Screens, bounds))
                    target = Clamp(target, size, display.WorkingArea);
            }
            target += RevealOffset();
            if (target == tool.Position)
                return;
            following = true;
            try {
                tool.Position = target;
            } finally {
                following = false;
            }
        }
    }

    // A tool crossing a shared edge can stay at its exact offset instead of
    // jumping a full window height when the majority moves to the next screen.
    static bool SpansScreens(Screens screens, PixelRect bounds) {
        int remaining = bounds.Width * bounds.Height;
        var displays = screens.All;
        for (int i = 0; i < displays.Count; i++) {
            var visible = displays[i].Bounds.Intersect(bounds);
            remaining -= visible.Width * visible.Height;
        }
        return remaining == 0;
    }

    static void PlaceBeside(Window tool, Window owner, PixelRect area, double scale, bool fallbackBottomLeft) {
        int gap = (int)Math.Round(8 * scale);
        int cascadeStep = (int)Math.Round(28 * scale);
        var origin = owner.PointToScreen(new Point(0, 0));
        int left = origin.X - gap;
        int right = owner.PointToScreen(new Point(owner.Bounds.Width, 0)).X + gap;
        int leftSpace = left - area.X;
        int rightSpace = area.Right - right;
        bool autoHeight = tool.SizeToContent == SizeToContent.Height;
        if (autoHeight)
            tool.MaxHeight = Math.Min(tool.MaxHeight, area.Height / scale);
        else
            tool.Height = Math.Clamp(tool.Height, tool.MinHeight, Math.Max(tool.MinHeight, area.Height / scale));
        // Auto-sized tools are re-clamped to their real ClientSize immediately after Show().
        var height = autoHeight ? 0 : tool.Height;
        var siblings = owner.OwnedWindows.Where(w => w != tool && w.IsVisible).Select(w => w.Position).ToList();

        PixelPoint Cascade(PixelPoint candidate, PixelSize size, bool avoidOwner) {
            var pos = Clamp(candidate, size, area);
            for (int i = 0; i < siblings.Count; i++) {
                if (siblings.Any(s => Math.Abs(s.X - pos.X) < cascadeStep / 2 && Math.Abs(s.Y - pos.Y) < cascadeStep / 2)) {
                    pos = Clamp(new PixelPoint(pos.X + cascadeStep, pos.Y + cascadeStep), size, area);
                } else {
                    break;
                }
            }
            if (avoidOwner) {
                var ownerSize = PixelSize.FromSize(owner.Bounds.Size, scale);
                var ownerRect = new PixelRect(origin, ownerSize);
                if (ownerRect.Intersects(new PixelRect(pos, size))) {
                    int aboveY = origin.Y - size.Height - gap;
                    int belowY = origin.Y + ownerSize.Height + gap;
                    if (belowY + size.Height <= area.Bottom)
                        pos = new PixelPoint(pos.X, belowY);
                    else if (aboveY >= area.Y)
                        pos = new PixelPoint(pos.X, aboveY);
                }
            }
            return pos;
        }

        if (fallbackBottomLeft) {
            tool.Width = Math.Clamp(tool.Width, tool.MinWidth, Math.Max(tool.MinWidth, area.Width / scale));
            var preferred = PixelSize.FromSize(new Size(tool.Width, height), scale);
            if (rightSpace >= preferred.Width || leftSpace >= preferred.Width) {
                int besideX = rightSpace >= preferred.Width && rightSpace >= leftSpace ? right : left - preferred.Width;
                tool.Position = Cascade(new PixelPoint(besideX, origin.Y), preferred, avoidOwner: true);
            } else {
                int inset = (int)Math.Round(16 * scale);
                int bottom = Math.Min(owner.PointToScreen(new Point(0, owner.Bounds.Height)).Y, area.Bottom);
                int fallbackX = Math.Max(origin.X, area.X) + inset;
                tool.Position = Cascade(new PixelPoint(fallbackX, bottom - preferred.Height - inset), preferred, avoidOwner: false);
            }
            return;
        }
        double available = (tool.CanResize ? Math.Max(leftSpace, rightSpace) : area.Width) / scale;
        tool.Width = Math.Clamp(tool.Width, tool.MinWidth, Math.Max(tool.MinWidth, available));
        var size = PixelSize.FromSize(new Size(tool.Width, height), scale);
        int x = leftSpace >= size.Width || leftSpace >= rightSpace ? left - size.Width : right;
        tool.Position = Cascade(new PixelPoint(x, origin.Y), size, avoidOwner: true);
    }

    static PixelPoint Clamp(PixelPoint position, PixelSize size, PixelRect area) => new(
        Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - size.Width)),
        Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
}
