using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;

namespace Desuwa.CorePlugin.Paint;

/// <summary>
/// Resolves one paint slot into a reusable Avalonia brush. Keep one resolver per slot on the UI
/// thread and dispose it when the slot is removed. The returned brush belongs to the resolver.
/// </summary>
public sealed class BrushResolver : IDisposable {
    BrushSpec? _requested;
    BrushSpec? _preview;
    BrushSpec? _value;
    Brush? _brush;
    Size _size;
    ElementContext? _context;
    BrushModel? _model;
    Control? _view;
    ImagePresentation? _presentation;
    CancellationTokenSource? _request;
    IImagePlayback? _previewPlayer;
    DispatcherTimer? _timer;
    long _lastTick;

    public event Action? ImageChanged;
    internal event Action? ImageSourceChanged;
    internal ImageSpec? RequestedImage => _requested as ImageSpec;

    internal void Mount(BrushModel model, ElementContext context, Control view) {
        Services = context.Services;
        (_model, _context, _view) = (model, context, view);
    }

    public IServiceProvider? Services {
        get;
        set {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            if (_value is ImageSpec)
                Resolve(null, default);
        }
    }

    public bool ImageFailed { get; private set; }

    /// <summary>
    /// Resolve again when the specification or the image target size in DIPs changes.
    /// Acrylic needs a visual layer; plain brush consumers receive its fallback color.
    /// </summary>
    public IBrush? Resolve(BrushSpec? value, Size targetSize) {
        // A driver can publish a new effective value on every frame of a gesture.
        // Keep it as the restore target without replacing the gesture's preview.
        if (_preview != null && (_preview.GetType() != value?.GetType() ||
            _preview is ImageSpec image && value is ImageSpec next && image.Source != next.Source))
            _preview = null;
        var previous = RequestedImage?.Source;
        _requested = value;
        var result = ResolveCurrent(_preview ?? value, targetSize);
        if (previous != RequestedImage?.Source) ImageSourceChanged?.Invoke();
        return result;
    }

    // A gesture only moves stops, coordinates or image transforms. Reusing
    // the same brush updates this visual's slot, never its model or mirrors.
    internal void Preview(BrushSpec? value) {
        if (value != null && value.GetType() != _requested?.GetType())
            return;
        // A transform gesture edits the base coordinates, never the driven source.
        _preview = value is ImageSpec image && RequestedImage is { } current && image.Source != current.Source
            ? image with { Source = current.Source } : value;
        ResolveCurrent(_preview ?? _requested, _size);
    }

    IBrush? ResolveCurrent(BrushSpec? value, Size targetSize) {
        if (_value == value && (value is not ImageSpec || _size == targetSize))
            return _brush;

        if (_value is ImageSpec previous && (value is not ImageSpec next || previous.Source != next.Source))
            ReleaseImage();

        _brush = value switch {
            null => null,
            SolidSpec solid => Solid(solid.Color),
            AcrylicSpec acrylic => Solid(acrylic.Fallback),
            LinearSpec linear => Linear(linear),
            RadialSpec radial => Radial(radial),
            ImageSpec image => Image(image, targetSize),
            _ => throw new NotSupportedException($"Unsupported brush type: {value.GetType().Name}")
        };
        if (_brush != null) {
            _brush.Opacity = value!.Opacity;
            if (_brush is GradientBrush gradient && value is GradientSpec spec &&
                (_value is not GradientSpec old || old.GetType() != spec.GetType() || old.Stops != spec.Stops))
                UpdateStops(gradient.GradientStops, spec);
        }
        _value = value;
        _size = targetSize;
        return _brush;
    }

    SolidColorBrush Solid(Color color) {
        var brush = _brush as SolidColorBrush ?? new SolidColorBrush();
        brush.Color = color;
        return brush;
    }

    LinearGradientBrush Linear(LinearSpec spec) {
        var brush = _brush as LinearGradientBrush ?? new LinearGradientBrush();
        brush.StartPoint = new RelativePoint(spec.Start, RelativeUnit.Relative);
        brush.EndPoint = new RelativePoint(spec.End, RelativeUnit.Relative);
        return brush;
    }

    RadialGradientBrush Radial(RadialSpec spec) {
        var brush = _brush as RadialGradientBrush ?? new RadialGradientBrush();
        brush.Center = new RelativePoint(spec.Center, RelativeUnit.Relative);
        brush.GradientOrigin = new RelativePoint(spec.Origin, RelativeUnit.Relative);
        brush.RadiusX = new RelativeScalar(spec.RadiusX, RelativeUnit.Relative);
        brush.RadiusY = new RelativeScalar(spec.RadiusY, RelativeUnit.Relative);
        return brush;
    }

    static void UpdateStops(GradientStops stops, GradientSpec spec) {
        while (stops.Count > spec.Stops.Length)
            stops.RemoveAt(stops.Count - 1);
        for (int i = 0; i < spec.Stops.Length; i++) {
            var stop = spec.Stops[i];
            if (i == stops.Count)
                stops.Add(new GradientStop(stop.Color, stop.Offset));
            else {
                stops[i].Color = stop.Color;
                stops[i].Offset = stop.Offset;
            }
        }
    }

    ImageBrush? Image(ImageSpec spec, Size target) {
        if (spec.Source == null) return null;
        if (_value is ImageSpec previous && previous.Source == spec.Source && _brush is ImageBrush current) {
            Position(current, spec, target);
            return current;
        }
        var brush = new ImageBrush { Stretch = Stretch.Fill };
        if (_context is { Purpose: ScenePurpose.Thumbnail }) {
            brush.Source = _context.Services.Require<PreviewMedia>().BrushFrame(spec.Source);
            ImageFailed = brush.Source == null;
        } else if (_context != null) {
            _presentation = ImagePlaybackService.Acquire(_context, _view!, spec.Source, _model, OnFrame);
            brush.Source = _presentation.Frame.Current;
            ImageFailed = _presentation.Active && !_presentation.Playback.Loading && brush.Source == null;
        } else {
            LoadPreview(spec.Source, brush);
        }
        Position(brush, spec, target);
        return brush;
    }

    void OnFrame(ImageFrame frame) {
        if (_presentation == null || _brush is not ImageBrush brush || _value is not ImageSpec spec) return;
        ImageFailed = !_presentation.Playback.Loading && frame.Current == null;
        brush.Source = frame.Current;
        Position(brush, spec, _size);
        ImageChanged?.Invoke();
    }

    // Swatches and parameter editors can run outside a scene. Their lifetime is the attached brush.
    async void LoadPreview(ResourceReference source, ImageBrush brush) {
        using var request = _request = new CancellationTokenSource();
        var images = Services?.Get<IImageResourceService>() ?? new ImageResourceService(Services);
        try {
            var player = await images.OpenAsync(source, request.Token);
            if (_request != request) {
                player?.Dispose();
                return;
            }
            _request = null;
            _previewPlayer = player;
            ImageFailed = player == null;
            brush.Source = player?.Bitmap;
            if (player is { IsAnimated: true }) {
                player.FrameReady += PreviewFrameReady;
                _lastTick = System.Diagnostics.Stopwatch.GetTimestamp();
                _timer = new DispatcherTimer { Interval = player.Remaining() };
                _timer.Tick += PreviewTick;
                _timer.Start();
            }
            if (_value is ImageSpec spec && _brush == brush) {
                Position(brush, spec, _size);
                ImageChanged?.Invoke();
            }
        } catch (OperationCanceledException) when (request.IsCancellationRequested) { }
    }

    void PreviewFrameReady(long _) {
        if (_brush is not ImageBrush brush) return;
        brush.Source = _previewPlayer!.Bitmap;
        ImageChanged?.Invoke();
    }

    void PreviewTick(object? sender, EventArgs e) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var player = _previewPlayer!;
        player.Advance(System.Diagnostics.Stopwatch.GetElapsedTime(_lastTick, now));
        _lastTick = now;
        if (!player.IsAnimated) _timer!.Stop();
        else _timer!.Interval = TimeSpan.FromMilliseconds(Math.Max(16, player.Remaining().TotalMilliseconds));
    }

    static void Position(ImageBrush brush, ImageSpec spec, Size target) {
        if (brush.Source is Bitmap bitmap && target.Width > 0 && target.Height > 0) {
            // Place the full, uncut image. Transforming a fitted ImageBrush would pan a tile
            // already cropped to the viewport, exposing empty edges in UniformToFill mode.
            var fitted = spec.Stretch.CalculateSize(target, bitmap.Size);
            double width = fitted.Width / target.Width;
            double height = fitted.Height / target.Height;
            double x = spec.AlignmentX switch { AlignmentX.Left => 0, AlignmentX.Right => 1 - width, _ => (1 - width) / 2 };
            double y = spec.AlignmentY switch { AlignmentY.Top => 0, AlignmentY.Bottom => 1 - height, _ => (1 - height) / 2 };
            brush.DestinationRect = new RelativeRect(
                (x - .5) * spec.Zoom + .5 + spec.OffsetX, (y - .5) * spec.Zoom + .5 + spec.OffsetY,
                width * spec.Zoom, height * spec.Zoom, RelativeUnit.Relative);
        }
    }

    void ReleaseImage() {
        if (_brush is ImageBrush image) image.Source = null;
        _presentation?.Dispose();
        _presentation = null;
        _request?.Cancel();
        _request = null;
        _timer?.Stop();
        _timer = null;
        _previewPlayer?.Dispose();
        _previewPlayer = null;
        ImageFailed = false;
    }

    public void Dispose() => Resolve(null, default);
}
