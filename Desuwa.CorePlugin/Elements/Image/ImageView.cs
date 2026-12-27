using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed class ImageView : Control, IElementView<ImageElement> {
    const double DefaultMaxSize = 320;
    static readonly Size PlaceholderSize = new(220, 150);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 32, 32, 32));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    ImageElement? _element;
    ImagePresentation? _presentation;
    MediaSourceBinding? _source;
    internal ImagePlayback? Playback => _presentation?.Playback;

    public void Mount(ImageElement element, ElementContext context) {
        _element = element;
        _source = new(context, ImageElement.SourceField, () => element.Source, source => {
            _presentation?.Dispose();
            _presentation = ImagePlaybackService.Acquire(context, this, source);
            element.SetFrameCount(_presentation.Playback.FrameCount);
            _presentation.SourceChanged();
        });
    }

    public void Unmount() {
        _source?.Dispose();
        _source = null;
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
            if (infW && infH) {
                var scale = Math.Min(1, Math.Min(DefaultMaxSize / natural.Width, DefaultMaxSize / natural.Height));
                return new Size(Math.Round(natural.Width * scale), Math.Round(natural.Height * scale));
            }
            var aspect = natural.Width / natural.Height;
            return infW
                ? new Size(Math.Round(availableSize.Height * aspect), availableSize.Height)
                : new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
        }
        return new Size(
            infW ? PlaceholderSize.Width : availableSize.Width,
            infH ? PlaceholderSize.Height : availableSize.Height);
    }

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);
        var frame = _presentation?.Frame ?? default;
        if (frame.Current is { Size: { Width: > 0, Height: > 0 } natural } bitmap && _element is { } element) {
            var fitted = element.Stretch.CalculateSize(bounds.Size, natural);
            var x = element.AlignmentX switch {
                AlignmentX.Left => 0,
                AlignmentX.Right => bounds.Width - fitted.Width,
                _ => (bounds.Width - fitted.Width) / 2
            };
            var y = element.AlignmentY switch {
                AlignmentY.Top => 0,
                AlignmentY.Bottom => bounds.Height - fitted.Height,
                _ => (bounds.Height - fitted.Height) / 2
            };
            context.DrawImage(bitmap, new Rect(x, y, fitted.Width, fitted.Height));
            return;
        }

        context.DrawRectangle(PlaceholderFill, PlaceholderBorder, new RoundedRect(bounds.Deflate(0.5), 8));
        var label = Playback?.Loading == true ? "正在加载图片…" : frame.HasSource ? "无法读取图片" : "尚未选择图片";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        var origin = new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2);
        context.DrawText(formatted, origin);
    }
}
