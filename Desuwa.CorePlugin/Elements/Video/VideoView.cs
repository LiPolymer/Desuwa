using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Video;

public sealed class VideoView : Control, IElementView<VideoElement> {
    static readonly Size DefaultSize = new(480, 270);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 28, 30, 38));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    VideoElement? _element;
    ElementContext? _context;
    readonly Action _present;
    VideoPlaybackService? _service;
    VideoPlayback? _playback;
    VideoFrame? _frame;
    long _sequence;

    public VideoView() => _present = Present;
    public long PresentedFrames { get; private set; }
    public VideoPlaybackMetrics? Playback => _playback?.Metrics;
    public bool IsReady => _playback?.Ready == true;
    public bool HasError => _playback?.Failed == true;
    internal double Demand => VisualRoot != null && _context is { IsPresenting: true } context
        ? context.PresentationRate : 0;

    public void Mount(VideoElement element, ElementContext context) {
        _element = element;
        _context = context;
        _service = context.Services.GetService(typeof(VideoPlaybackService)) as VideoPlaybackService
            ?? throw new InvalidOperationException("Video requires the session VideoPlaybackService.");
        _playback = _service.Acquire(element, context, this);
        context.PresentationChanged += RefreshDemand;
        RefreshDemand();
    }

    public void Unmount() {
        if (_context == null)
            return;
        _context.PresentationChanged -= RefreshDemand;
        _context.CancelFrame(_present);
        _frame?.Release();
        _frame = null;
        _service!.Release(_element!, this);
        _service = null;
        _playback = null;
        _context = null;
        _element = null;
        _sequence = 0;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        RefreshDemand();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnDetachedFromVisualTree(e);
        RefreshDemand();
    }

    void RefreshDemand() {
        _playback?.UpdateDemand();
        if (Demand > 0)
            FrameAvailable();
        else
            _context?.CancelFrame(_present);
    }

    internal void SourceChanged() {
        _context?.CancelFrame(_present);
        _frame?.Release();
        _frame = null;
        _sequence = 0;
        InvalidateMeasure();
        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    internal void FrameAvailable() {
        if (Demand > 0 && Playback is { } metrics && metrics.TransferredFrames != _sequence)
            _context!.RequestFrame(_present);
    }

    void Present() {
        if (_playback?.Frame is not { } next || Playback is not { } metrics || metrics.TransferredFrames == _sequence)
            return;
        next.Acquire();
        _frame?.Release();
        _frame = next;
        _sequence = metrics.TransferredFrames;
        PresentedFrames++;
        InvalidateVisual();
        _context!.InvalidatePresentation();
    }

    protected override Size MeasureOverride(Size availableSize) {
        var infW = double.IsInfinity(availableSize.Width);
        var infH = double.IsInfinity(availableSize.Height);
        if (!infW && !infH)
            return availableSize;
        if (_element is { VideoWidth: > 0, VideoHeight: > 0 }) {
            var aspect = (double)_element.VideoWidth / _element.VideoHeight;
            if (infW && infH)
                return new Size(DefaultSize.Width, Math.Round(DefaultSize.Width / aspect));
            return infW
                ? new Size(Math.Round(availableSize.Height * aspect), availableSize.Height)
                : new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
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

        if (_frame?.Bitmap is { Size: { Width: > 0, Height: > 0 } natural } bitmap &&
            _element is { } element) {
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
        var label = !OperatingSystem.IsWindows()
            ? "当前环境不支持视频播放"
            : string.IsNullOrWhiteSpace(_element?.Path)
                ? "尚未选择视频"
                : HasError
                    ? "无法播放该视频"
                    : "正在加载视频…";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(formatted, new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2));
    }
}
