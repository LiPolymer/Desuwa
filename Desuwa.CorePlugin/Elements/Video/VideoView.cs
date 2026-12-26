using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
    MediaSourceBinding? _source;
    VideoPlayback? _playback;
    VideoImage? _frame;

    public VideoView() => _present = Present;
    internal long PresentedFrames { get; private set; }
    internal double OutputDivisor { get; private set; } = 1;
    internal VideoPlaybackMetrics? Playback => _playback?.Metrics;
    internal bool IsReady => _playback?.Ready == true;
    internal bool HasError => _playback?.Failed == true;
    internal double Demand => VisualRoot != null && _context is { IsPresenting: true } context
        ? context.PresentationRate : 0;

    public void Mount(VideoElement element, ElementContext context) {
        _element = element;
        RenderOptions.SetBitmapInterpolationMode(this, element.InterpolationMode);
        _context = context;
        _service = context.Services.Require<VideoPlaybackService>();
        _source = new(context, VideoElement.SourceField, () => element.Source, source => {
            if (_playback != null) {
                SourceChanged();
                _service.Release(element, _playback, this);
                element.SetMetadata(0, 0, 0, null);
            }
            _playback = _service.Acquire(element, source, context, this);
            RefreshDemand();
        });
        context.PresentationChanged += RefreshDemand;
    }

    public void Unmount() {
        if (_context == null)
            return;
        _context.PresentationChanged -= RefreshDemand;
        _context.CancelFrame(_present);
        _frame?.Release();
        _frame = null;
        _source!.Dispose();
        _source = null;
        _service!.Release(_element!, _playback!, this);
        _service = null;
        _playback = null;
        _context = null;
        _element = null;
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
        OutputDivisor = 1;
        _context?.CancelFrame(_present);
        _frame?.Release();
        _frame = null;
        InvalidateMeasure();
        InvalidateVisual();
        _context?.InvalidatePresentation();
    }

    internal void InvalidateImage() {
        RenderOptions.SetBitmapInterpolationMode(this, _element!.InterpolationMode);
        InvalidateVisual();
        _context!.InvalidatePresentation();
    }

    internal void FrameAvailable() {
        if (Demand > 0 && _playback?.Frame is { } next && next != _frame)
            _context!.RequestFrame(_present);
    }

    void Present() {
        if (_playback?.Frame is not { } next || next == _frame)
            return;
        var divisor = GetOutputDivisor();
        if (OutputDivisor != divisor) {
            OutputDivisor = divisor;
            _playback.UpdateDemand();
        }
        next.Acquire();
        _frame?.Release();
        _frame = next;
        PresentedFrames++;
        InvalidateVisual();
        _context!.InvalidatePresentation();
    }

    // Round up to a stable texture tier. Include 3/4 resolution so a 4K source
    // covering a 1600p desktop need not cross the GPU bridge at full resolution.
    double GetOutputDivisor() {
        if (_element is not { VideoWidth: > 0, VideoHeight: > 0 } model ||
            model.InterpolationMode == BitmapInterpolationMode.None || model.Stretch == Stretch.None ||
            Bounds.Width <= 0 || Bounds.Height <= 0 || TopLevel.GetTopLevel(this) is not { } root)
            return 1;
        var source = new Size(model.VideoWidth, model.VideoHeight);
        var fitted = model.Stretch.CalculateSize(Bounds.Size, source);
        double x = fitted.Width / source.Width * root.RenderScaling;
        double y = fitted.Height / source.Height * root.RenderScaling;
        if (this.TransformToVisual(root) is { } transform) {
            x *= Math.Sqrt(transform.M11 * transform.M11 + transform.M12 * transform.M12);
            y *= Math.Sqrt(transform.M21 * transform.M21 + transform.M22 * transform.M22);
        }
        double scale = Math.Max(x, y);
        int divisor = 1;
        while (divisor < 16 && scale * divisor <= 0.5)
            divisor *= 2;
        return divisor < 16 && scale * divisor <= 0.75 ? divisor * (4d / 3) : divisor;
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

        if (_frame?.Bitmap is { } bitmap && _element is { } element) {
            var natural = new Size(element.VideoWidth, element.VideoHeight);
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
        var label = _playback?.Source is null
            ? "尚未选择视频" : HasError ? "无法播放该视频" : "正在加载视频…";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(formatted, new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2));
    }
}
