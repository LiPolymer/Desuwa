using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
    ElementContext? _context;
    AnimatedBitmapPlayer? _player;
    string? _loadedPath;
    bool _loadFailed;
    bool _ticking;

    public void Mount(ImageElement element, ElementContext context) {
        _element = element;
        _context = context;
        ApplyRenderOptions();
        element.PropertyChanged += OnChanged;
        if (VisualRoot != null)
            Reload();
    }

    public void Unmount() {
        StopTicking();
        if (_element is not null)
            _element.PropertyChanged -= OnChanged;
        _element = null;
        _context = null;
        ReleaseBitmap();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        StopTicking();
        base.OnDetachedFromVisualTree(e);
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(ImageElement.Path)) {
            Reload();
            InvalidateMeasure();
        } else if (e.PropertyName is nameof(ImageElement.IsPlaying) or nameof(ImageElement.PlaybackSpeed)) {
            UpdateTicking();
        } else if (e.PropertyName == nameof(ImageElement.InterpolationMode)) {
            ApplyRenderOptions();
            InvalidateVisual();
        } else {
            InvalidateVisual();
        }
    }

    void ApplyRenderOptions() {
        if (_element is { } element)
            RenderOptions.SetBitmapInterpolationMode(this, element.InterpolationMode);
    }

    void Reload() {
        var path = _element?.Path ?? string.Empty;
        if (_loadedPath == path && (_player != null || _loadFailed || string.IsNullOrWhiteSpace(path))) {
            UpdateTicking();
            return;
        }
        ReleaseBitmap();
        _loadedPath = path;
        if (string.IsNullOrWhiteSpace(path)) {
            _element?.SetFrameCount(0);
            UpdateTicking();
            InvalidateVisual();
            return;
        }
        if (AnimatedBitmapPlayer.TryLoad(path, out var loaded)) {
            _player = loaded;
            _element?.SetFrameCount(loaded!.FrameCount);
        } else {
            _loadFailed = true;
            _element?.SetFrameCount(0);
        }
        UpdateTicking();
        InvalidateVisual();
    }

    void ReleaseBitmap() {
        _player?.Dispose();
        _player = null;
        _loadedPath = null;
        _loadFailed = false;
    }

    void UpdateTicking() {
        bool shouldTick = VisualRoot != null && _context != null && _element != null &&
            _player is { IsAnimated: true } && _element.IsPlaying && _element.PlaybackSpeed > 0;
        if (shouldTick && !_ticking) {
            _ticking = true;
            _context!.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking) {
            StopTicking();
        }
    }

    void StopTicking() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
    }

    void OnFrameTick(TimeSpan delta) {
        if (_player != null && _element is { IsPlaying: true } element &&
            _player.Advance(delta, element.PlaybackSpeed)) {
            InvalidateVisual();
            _context?.InvalidatePresentation();
        }
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (_player is { NaturalSize: { Width: > 0, Height: > 0 } natural }) {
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
        if (_player?.Bitmap is { Size: { Width: > 0, Height: > 0 } natural } bitmap && _element is { } element) {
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
