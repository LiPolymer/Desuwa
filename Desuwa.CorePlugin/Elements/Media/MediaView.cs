using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using System.ComponentModel;

namespace Desuwa.CorePlugin.Elements.Media;

public sealed class MediaView : Control, IElementView<MediaElement> {
    static readonly Size DefaultSize = new(480, 270);
    static readonly IBrush PlaceholderFill = new SolidColorBrush(Color.FromArgb(90, 28, 30, 38));
    static readonly Pen PlaceholderBorder = new(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
    static readonly IBrush PlaceholderText = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    MediaElement? _element;
    ElementContext? _context;
    readonly Action _present;
    VideoPlaybackService? _service;
    IDriverValues? _drivers;
    ResourceReference? _source;
    ImagePresentation? _image;
    internal ImagePlayback? ImagePlayback => _image?.Playback;
    internal bool IsVideo => _playback != null;
    VideoPlayback? _playback;
    VideoImage? _frame;

    public MediaView() => _present = Present;
    internal long PresentedFrames { get; private set; }
    internal double OutputDivisor { get; private set; } = 1;
    internal VideoPlaybackMetrics? Playback => _playback?.Metrics;
    internal bool IsReady => _playback?.Ready == true;
    internal bool HasError => _playback?.Failed == true;
    internal double Demand => VisualRoot != null && _context is { IsPresenting: true } context
        ? context.PresentationRate : 0;

    public void Mount(MediaElement element, ElementContext context) {
        _element = element;
        _context = context;
        RenderOptions.SetBitmapInterpolationMode(this, element.InterpolationMode);
        _drivers = context.BindDrivers(Apply);
        if (_image == null && _playback == null) Apply(_drivers);
        element.PropertyChanged += OnChanged;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(MediaElement.Source) or nameof(MediaElement.IsPlaying) or nameof(MediaElement.IsLooping)
            or nameof(MediaElement.PlaybackSpeed) or nameof(MediaElement.IsMuted) or nameof(MediaElement.Volume))
            Apply(_drivers!);
    }

    void Apply(IDriverValues values) {
        if (_element is not { } model || _context is not { } context) return;
        var source = values.Get(MediaElement.SourceField, model.Source);
        var options = new PlaybackOptions(values.Get(MediaElement.IsPlayingField, model.IsPlaying),
            values.Get(MediaElement.IsLoopingField, model.IsLooping), values.Get(MediaElement.PlaybackSpeedField, model.PlaybackSpeed),
            values.Get(MediaElement.IsMutedField, model.IsMuted), values.Get(MediaElement.VolumeField, model.Volume));
        if (_source != source || _image == null && _playback == null) {
            ReleaseBackend();
            _source = source;
            if (MediaFiles.UsesVideo(source)) {
                model.SetFrameCount(0);
                _service = context.Services.Require<VideoPlaybackService>();
                _playback = _service.Acquire(model, source, context, this);
                context.PresentationChanged += RefreshDemand;
                _playback.Configure(options);
                RefreshDemand();
                return;
            } else {
                model.SetMetadata(0, 0, 0, null);
                _image = ImagePlaybackService.Acquire(context, this, source);
                model.SetFrameCount(_image.Playback.FrameCount);
                _image.SourceChanged();
            }
            InvalidateMeasure();
            InvalidateVisual();
        }
        _image?.Playback.Configure(options);
        _playback?.Configure(options);
    }

    void ReleaseBackend() {
        _image?.Dispose();
        _image = null;
        if (_playback == null) return;
        _context!.PresentationChanged -= RefreshDemand;
        SourceChanged();
        _service!.Release(_element!, _playback, this);
        _service = null;
        _playback = null;
    }

    public void Unmount() {
        if (_element == null) return;
        _element.PropertyChanged -= OnChanged;
        ReleaseBackend();
        _drivers = null;
        _source = null;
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
        if (_element is not { } model || _playback is not { Width: > 0, Height: > 0 } ||
            model.InterpolationMode == BitmapInterpolationMode.None || model.Stretch == Stretch.None ||
            Bounds.Width <= 0 || Bounds.Height <= 0 || TopLevel.GetTopLevel(this) is not { } root)
            return 1;
        var source = NaturalSize;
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
        var natural = NaturalSize;
        if (natural.Width > 0 && natural.Height > 0) {
            var aspect = natural.Width / natural.Height;
            if (infW && infH) {
                if (_image != null) {
                    var scale = Math.Min(1, 320 / Math.Max(natural.Width, natural.Height));
                    return new Size(Math.Round(natural.Width * scale), Math.Round(natural.Height * scale));
                }
                return new Size(DefaultSize.Width, Math.Round(DefaultSize.Width / aspect));
            }
            return infW
                ? new Size(Math.Round(availableSize.Height * aspect), availableSize.Height)
                : new Size(availableSize.Width, Math.Round(availableSize.Width / aspect));
        }
        return new Size(
            infW ? DefaultSize.Width : availableSize.Width,
            infH ? DefaultSize.Height : availableSize.Height);
    }

    Size NaturalSize => _image?.Frame.Current?.Size ?? (_playback is { } video ? new Size(video.Width, video.Height) : default);

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);

        if ((_image?.Frame.Current ?? _frame?.Bitmap) is { } bitmap && _element is { } element) {
            var natural = NaturalSize;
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
        var label = _source == null ? "尚未选择媒体" : _image != null
            ? _image.Playback.Loading ? "正在加载图片…" : "无法读取图片"
            : HasError ? "无法播放该视频" : "正在加载视频…";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(formatted, new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2));
    }
}
