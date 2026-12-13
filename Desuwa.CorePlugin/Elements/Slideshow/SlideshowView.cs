using System.ComponentModel;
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
    static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif"
    };

    SlideshowElement? _element;
    ElementContext? _context;
    string? _loadedFolder;
    string[] _files = [];
    int _index = -1;
    AnimatedBitmapPlayer? _current;
    AnimatedBitmapPlayer? _previous;
    double _holdElapsed;
    double _fadeProgress = 1;
    bool _transitioning;
    bool _ticking;

    public void Mount(SlideshowElement element, ElementContext context) {
        _element = element;
        _context = context;
        element.PropertyChanged += OnChanged;
        element.SkipRequested += Advance;
        if (VisualRoot != null)
            ReloadFolder();
    }

    public void Unmount() {
        StopTicking();
        if (_element is not null) {
            _element.PropertyChanged -= OnChanged;
            _element.SkipRequested -= Advance;
        }
        _element = null;
        _context = null;
        _loadedFolder = null;
        ReleaseBitmaps();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        var folder = _element?.FolderPath ?? string.Empty;
        if (_loadedFolder == folder && (_current != null || _files.Length == 0)) {
            UpdateTicking();
            InvalidateVisual();
        } else {
            ReloadFolder();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        StopTicking();
        base.OnDetachedFromVisualTree(e);
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        if (e.PropertyName == nameof(SlideshowElement.FolderPath)) {
            ReloadFolder();
        } else if (e.PropertyName is nameof(SlideshowElement.Stretch) or nameof(SlideshowElement.AlignmentX)
                   or nameof(SlideshowElement.AlignmentY)) {
            InvalidateVisual();
        }
    }

    internal static string[] ScanImages(string? folder) {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return [];
        try {
            return Directory.EnumerateFiles(folder)
                .Where(path => SupportedExtensions.Contains(Path.GetExtension(path)))
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return [];
        }
    }

    void ReloadFolder() {
        ReleaseBitmaps();
        _loadedFolder = _element?.FolderPath ?? string.Empty;
        _files = ScanImages(_element?.FolderPath);
        _index = -1;
        _holdElapsed = 0;
        _fadeProgress = 1;
        _transitioning = false;

        if (_files.Length > 0) {
            var firstIndex = _element is { Shuffle: true } && _files.Length > 1
                ? Random.Shared.Next(_files.Length)
                : 0;
            LoadNextBitmap(firstIndex, immediate: true);
        }

        UpdateTicking();
        InvalidateVisual();
    }

    void Advance() {
        if (_element is null || VisualRoot == null)
            return;
        var latest = ScanImages(_element.FolderPath);
        if (latest.Length == 0) {
            ReloadFolder();
            return;
        }
        _files = latest;
        int nextIndex;
        if (_files.Length == 1) {
            nextIndex = 0;
        } else if (_element.Shuffle) {
            nextIndex = Random.Shared.Next(_files.Length - 1);
            if (nextIndex >= _index)
                nextIndex++;
        } else {
            nextIndex = (_index + 1) % _files.Length;
        }
        _holdElapsed = 0;
        LoadNextBitmap(nextIndex, immediate: false);
        UpdateTicking();
        InvalidateVisual();
    }

    void LoadNextBitmap(int startIndex, bool immediate) {
        for (int attempt = 0; attempt < _files.Length; attempt++) {
            int candidate = (startIndex + attempt) % _files.Length;
            if (AnimatedBitmapPlayer.TryLoad(_files[candidate], out var player)) {
                _previous?.Dispose();
                if (!immediate && _current != null && (_element?.TransitionMs ?? 0) > 0) {
                    _previous = _current;
                    _fadeProgress = 0;
                    _transitioning = true;
                } else {
                    _current?.Dispose();
                    _previous = null;
                    _fadeProgress = 1;
                    _transitioning = false;
                }
                _current = player;
                _index = candidate;
                return;
            }
        }
        ReleaseBitmaps();
    }

    void UpdateTicking() {
        bool hasAnimation = _current is { IsAnimated: true } || _previous is { IsAnimated: true };
        bool shouldTick = VisualRoot != null && _context != null && (_transitioning || _files.Length > 1 || hasAnimation);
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
        if (_element is not { } element)
            return;

        bool redraw = false;
        if (_current is { IsAnimated: true } && _current.Advance(delta, 1.0))
            redraw = true;
        if (_previous is { IsAnimated: true } && _previous.Advance(delta, 1.0))
            redraw = true;

        if (_transitioning) {
            var duration = Math.Max(1, element.TransitionMs) / 1000.0;
            _fadeProgress = Math.Min(1, _fadeProgress + delta.TotalSeconds / duration);
            if (_fadeProgress >= 1) {
                _transitioning = false;
                _previous?.Dispose();
                _previous = null;
                UpdateTicking();
            }
            redraw = true;
        } else if (_files.Length > 1) {
            _holdElapsed += delta.TotalSeconds;
            if (_holdElapsed >= element.IntervalSeconds) {
                Advance();
                return;
            }
        }

        if (redraw)
            InvalidateVisual();
    }

    void ReleaseBitmaps() {
        _current?.Dispose();
        _current = null;
        _previous?.Dispose();
        _previous = null;
        _transitioning = false;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (_current is { NaturalSize: { Width: > 0, Height: > 0 } natural }) {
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

        if (_current?.Bitmap is { } currentBitmap && _element is { } element) {
            if (_previous?.Bitmap is { } previousBitmap && _transitioning) {
                DrawFitted(context, previousBitmap, bounds.Size, element);
                using var opacity = context.PushOpacity(EaseInOut(_fadeProgress));
                DrawFitted(context, currentBitmap, bounds.Size, element);
            } else {
                DrawFitted(context, currentBitmap, bounds.Size, element);
            }
            return;
        }

        context.DrawRectangle(PlaceholderFill, PlaceholderBorder, new RoundedRect(bounds.Deflate(0.5), 8));
        var message = string.IsNullOrWhiteSpace(_element?.FolderPath)
            ? "尚未选择壁纸文件夹"
            : "文件夹中未找到可用图片";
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
