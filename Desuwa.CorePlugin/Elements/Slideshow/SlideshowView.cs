using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Slideshow;

public sealed class SlideshowView : Control, IElementView<SlideshowElement> {
    static readonly Size DefaultSize = new(480, 300);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 32, 32, 32));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    SlideshowElement? _element;
    ImagePresentation? _presentation;
    internal ImagePlayback? Playback => _presentation?.Playback;

    public void Mount(SlideshowElement element, ElementContext context) {
        _element = element;
        _presentation = ImagePlaybackService.Acquire(context, this);
    }

    public void Unmount() {
        _presentation?.Dispose();
        _presentation = null;
        _element = null;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (_presentation?.Frame.Current?.Size is { Width: > 0, Height: > 0 } natural) {
            var aspect = natural.Width / natural.Height;
            if (!infW)
                return new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
            if (!infH)
                return new Size(Math.Round(availableSize.Height * aspect), availableSize.Height);
        }
        return new Size(
            infW ? DefaultSize.Width : availableSize.Width,
            infH ? DefaultSize.Height : availableSize.Height);
    }

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);

        var frame = _presentation?.Frame ?? default;
        if (frame.Current is { } currentBitmap && _element is { } element) {
            if (frame.Previous is { } previousBitmap) {
                DrawFitted(context, previousBitmap, bounds.Size, element);
                using var opacity = context.PushOpacity(EaseInOut(frame.Progress));
                DrawFitted(context, currentBitmap, bounds.Size, element);
            } else {
                DrawFitted(context, currentBitmap, bounds.Size, element);
            }
            return;
        }

        context.DrawRectangle(PlaceholderFill, PlaceholderBorder, new RoundedRect(bounds.Deflate(0.5), 8));
        var message = Playback?.Loading == true ? "正在加载图片…" : frame.HasSource ? "文件夹中未找到可用图片" : "尚未选择壁纸文件夹";
        var text = new FormattedText(message, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(text, new Point((bounds.Width - text.Width) / 2, (bounds.Height - text.Height) / 2));
    }

    static double EaseInOut(double t) => t * t * (3 - 2 * t);

    static void DrawFitted(DrawingContext context, Bitmap bitmap, Size targetSize, SlideshowElement element) {
        var natural = bitmap.Size;
        if (natural.Width <= 0 || natural.Height <= 0)
            return;
        var fitted = element.Stretch.CalculateSize(targetSize, natural);
        var x = element.AlignmentX switch {
            AlignmentX.Left => 0,
            AlignmentX.Right => targetSize.Width - fitted.Width,
            _ => (targetSize.Width - fitted.Width) / 2
        };
        var y = element.AlignmentY switch {
            AlignmentY.Top => 0,
            AlignmentY.Bottom => targetSize.Height - fitted.Height,
            _ => (targetSize.Height - fitted.Height) / 2
        };
        context.DrawImage(bitmap, new Rect(x, y, fitted.Width, fitted.Height));
    }
}
