using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Image;

public sealed class ImageView : Control, IElementView<ImageElement> {
    const double DefaultMaxSize = 320;
    static readonly Size PlaceholderSize = new(220, 150);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 32, 32, 32));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    ImageElement? _element;
    Bitmap? _bitmap;
    string? _loadedPath;
    bool _loadFailed;

    public void Mount(ImageElement element, ElementContext context) {
        _element = element;
        element.PropertyChanged += OnChanged;
        if (VisualRoot != null)
            Reload();
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        ReleaseBitmap();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        ReleaseBitmap();
        base.OnDetachedFromVisualTree(e);
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(ImageElement.Path)) {
            Reload();
            InvalidateMeasure();
        } else {
            InvalidateVisual();
        }
    }

    void Reload() {
        var path = _element?.Path ?? string.Empty;
        if (_loadedPath == path && (_bitmap != null || _loadFailed || string.IsNullOrWhiteSpace(path)))
            return;
        ReleaseBitmap();
        _loadedPath = path;
        if (string.IsNullOrWhiteSpace(path)) {
            InvalidateVisual();
            return;
        }
        try {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _bitmap = new Bitmap(stream);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            _loadFailed = true;
        }
        InvalidateVisual();
    }

    void ReleaseBitmap() {
        _bitmap?.Dispose();
        _bitmap = null;
        _loadedPath = null;
        _loadFailed = false;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (_bitmap is not { Size: { Width: > 0, Height: > 0 } natural }) {
            return new Size(
                infW ? PlaceholderSize.Width : availableSize.Width,
                infH ? PlaceholderSize.Height : availableSize.Height);
        }
        if (infW && infH) {
            var scale = Math.Min(1, Math.Min(DefaultMaxSize / natural.Width, DefaultMaxSize / natural.Height));
            return new Size(Math.Round(natural.Width * scale), Math.Round(natural.Height * scale));
        }
        var aspect = natural.Width / natural.Height;
        return infW
            ? new Size(Math.Round(availableSize.Height * aspect), availableSize.Height)
            : new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
    }

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);
        if (_bitmap is { Size: { Width: > 0, Height: > 0 } natural } bitmap && _element is { } element) {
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
        var label = _loadFailed ? "无法读取图片" : "尚未选择图片";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        var origin = new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2);
        context.DrawText(formatted, origin);
    }
}
