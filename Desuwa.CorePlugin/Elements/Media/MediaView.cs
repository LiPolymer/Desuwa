using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Graphics;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using System.ComponentModel;

namespace Desuwa.CorePlugin.Elements.Media;

public sealed partial class MediaView : Control, IElementView<MediaElement>, IFrameReadiness, IRuntimeDiagnosticProvider {
    IEnumerable<RuntimeDiagnostic> IRuntimeDiagnosticProvider.GetDiagnostics() {
        // FFmpeg errors may contain local paths or remote credentials.
        var error = _element?.StatusError;
        if (!HasError && string.IsNullOrWhiteSpace(error)) yield break;
        var message = error switch {
            "找不到视频文件。" or "视频播放需要文件来源。" or "无法读取图片" => error,
            _ when IsVideo => "无法播放该视频。",
            _ => "无法读取媒体来源。"
        };
        yield return new("error", message, "media", MediaElement.SourceField.Id);
    }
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
    SequencePlayback? _slides;
    ImagePresentation? _image;
    internal ImagePlayback? ImagePlayback => _image?.Playback;
    internal bool IsVideo => _playback != null;
    VideoPlayback? _playback;
    VideoImage? _frame;

    public MediaView() {
        _present = Present;
        _advance = AdvanceTransition;
    }
    public bool HasFrame => _image?.Frame != null || _frame != null || _outgoing != null ||
        (_source == null && (_slides == null || _slides.IsEmpty));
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
        context.PresentationChanged += RefreshDemand;
        element.Transition.PropertyChanged += OnTransitionChanged;
        _transitionValues = context.BindDrivers(element.Transition, ApplyTransition, out _transitionBinding);
        _drivers = context.BindDrivers(Apply);
        if (_image == null && _playback == null) Apply(_drivers);
        element.PropertyChanged += OnChanged;
        element.MetadataChanged += OnMetadataChanged;
    }

    void OnMetadataChanged() {
        if (!string.IsNullOrEmpty(_element?.StatusError)) {
            EndTransition();
            InvalidateMeasure();
            InvalidateVisual();
            _context?.InvalidatePresentation();
        }
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(MediaElement.Source) or nameof(MediaElement.IsPlaying) or nameof(MediaElement.IsLooping)
            or nameof(MediaElement.Interval) or nameof(MediaElement.Shuffle)
            or nameof(MediaElement.PlaybackSpeed) or nameof(MediaElement.IsMuted) or nameof(MediaElement.Volume))
            Apply(_drivers!);
    }

    void SlideChanged() {
        if (_drivers != null) Apply(_drivers);
    }

    void Apply(IDriverValues values) {
        if (_element is not { } model || _context is not { } context) return;
        var source = values.Get(MediaElement.SourceField);
        var options = new PlaybackOptions(values.Get(MediaElement.IsPlayingField),
            values.Get(MediaElement.IsLoopingField), values.Get(MediaElement.PlaybackSpeedField),
            values.Get(MediaElement.IsMutedField), values.Get(MediaElement.VolumeField));
        model.SetDrivenCollection(source is ResourceCollection);
        if (source is ResourceCollection collection) {
            if (_slides == null) {
                _slides = new SequencePlayback(context, model.Slides);
                _slides.Changed += SlideChanged;
                _slides.SetActive(Demand > 0);
            }
            _slides.Configure(collection, MediaFiles.Image, MediaFiles.Image,
                values.Get(MediaElement.IntervalField),
                values.Get(MediaElement.ShuffleField), options.Playing);
            source = _slides.Current;
            if (source == null && _slides.Loading && _source != null) return;
        } else {
            ReleaseSlides();
        }
        // Coalesce interruptions without reading GPU frames back or retaining a tree of old transitions.
        _interrupted = _transitioning && source != null && _source != source && Demand > 0;
        if (!_interrupted && (_source != source || _image == null && _playback == null)) {
            if (source == null) EndTransition();
            else RetainCurrent();
            ReleaseBackend();
            _source = source;
            if (MediaFiles.UsesVideo(source)) {
                model.SetFrameCount(0);
                _service = context.Services.Require<VideoPlaybackService>();
                _playback = _service.Acquire(model, source, context, this);
                _playback.Configure(options);
                RefreshDemand();
                return;
            } else {
                model.SetMetadata(0, 0, 0, null);
                _image = ImagePlaybackService.Acquire(context, this, source, ready: StartTransition);
                model.SetFrameCount(_image.Playback.FrameCount);
                _image.SourceChanged();
                if (!_image.Playback.Loading && _image.Frame == null) EndTransition();
            }
            InvalidateMeasure();
            InvalidateVisual();
        }
        _image?.Playback.Configure(options);
        _playback?.Configure(options);
    }

    void ReleaseSlides() {
        _slides?.Dispose();
        _slides = null;
    }

    void ReleaseBackend() {
        _image?.Dispose();
        _image = null;
        if (_playback == null) return;
        SourceChanged();
        _service!.Release(_element!, _playback, this);
        _service = null;
        _playback = null;
    }

    public void Unmount() {
        if (_element == null) return;
        _element.PropertyChanged -= OnChanged;
        _element.MetadataChanged -= OnMetadataChanged;
        _element.Transition.PropertyChanged -= OnTransitionChanged;
        _context!.PresentationChanged -= RefreshDemand;
        _transitionBinding?.Dispose();
        _transitionBinding = null;
        _transitionValues = null;
        ReleaseSlides();
        EndTransition();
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
        if (_slides != null) {
            _slides.SetActive(Demand > 0);
            if (Demand > 0) SlideChanged();
        }
        _playback?.UpdateDemand();
        if (Demand > 0) {
            FrameAvailable();
            if (_transitioning) {
                _lastTick = _context!.Clock.Elapsed;
                _context.RequestFrame(_advance);
            } else if (_image?.Frame != null) {
                StartTransition();
            }
        } else {
            _context?.CancelFrame(_present);
            _context?.CancelFrame(_advance);
        }
    }

    internal void SourceChanged() {
        OutputDivisor = 1;
        _context?.CancelFrame(_present);
        _frame?.Release();
        _frame = null;
        if (HasError) EndTransition();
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
        StartTransition();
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
        var natural = _outgoing != null && !_transitioning ? _outgoingSize : NaturalSize;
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

    Size NaturalSize => _image?.Frame?.Size ?? (_playback is { Width: > 0, Height: > 0 } video
        ? new Size(video.Width, video.Height) : _frame?.Bitmap.Size ?? default);

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        using var clip = context.PushClip(bounds);

        if (_element is { } element) {
            var current = _image?.Frame ?? _frame?.Bitmap;
            if (_outgoing != null) {
                var outgoing = GpuFrame.ForDrawing(_outgoing);
                if (current != null && _transitioning)
                    DrawTransition(context, bounds, element, GpuFrame.ForDrawing(current), outgoing);
                else
                    context.DrawImage(outgoing, Fit(element, bounds, _outgoingSize));
                return;
            }
            if (current != null) {
                context.DrawImage(GpuFrame.ForDrawing(current), Fit(element, bounds, NaturalSize));
                return;
            }
        }

        if (_source == null && _slides == null && _element is { ShowPlaceholder: false }) return;
        context.DrawRectangle(PlaceholderFill, PlaceholderBorder, new RoundedRect(bounds.Deflate(0.5), 8));
        var label = _source == null ? _slides == null ? "尚未选择媒体" : _slides.Loading ? "正在加载集合…" : "集合中没有可用图片"
            : _image != null
            ? _image.Playback.Loading ? "正在加载图片…" : "无法读取图片"
            : HasError ? "无法播放该视频" : "正在加载视频…";
        var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, PlaceholderText);
        context.DrawText(formatted, new Point((bounds.Width - formatted.Width) / 2, (bounds.Height - formatted.Height) / 2));
    }
}
