using System.ComponentModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Elements.Media;

public sealed partial class MediaView {
    readonly Action _advance;
    IDriverValues? _transitionValues;
    IDisposable? _transitionBinding;
    Bitmap? _outgoing;
    Size _outgoingSize;
    IDisposable? _imageLease;
    VideoImage? _videoLease;
    bool _transitioning, _interrupted;
    TimeSpan _lastTick;
    double _progress;

    // Keep only the visible frame. VideoImage already owns a GPU reference; never download it.
    void RetainCurrent() {
        if ((_image?.Frame ?? _frame?.Bitmap) is not { } bitmap) return;
        EndTransition();
        _outgoingSize = NaturalSize;
        if (_frame != null) {
            _videoLease = _frame;
            _frame = null;
        } else if (_image!.Playback.Animated) {
            _imageLease = bitmap = FrameSnapshot.Copy(bitmap);
        } else {
            _image.Retire();
            _imageLease = _image;
            _image = null;
        }
        _outgoing = bitmap;
    }

    void OnTransitionChanged(object? sender, PropertyChangedEventArgs e) => ApplyTransition(_transitionValues!);

    void ApplyTransition(IDriverValues values) {
        _transitionValues = values;
        if (_transitioning && Duration <= 0) CompleteTransition();
    }

    double Duration {
        get {
            var t = _element!.Transition;
            return t.Kind == TransitionKind.None ? 0 : _transitionValues!.Get(MediaTransition.DurationField, t.Duration);
        }
    }

    internal void StartTransition() {
        if (_outgoing == null || _transitioning || Demand <= 0) return;
        if (Duration <= 0) {
            EndTransition();
            return;
        }
        _lastTick = _context!.Clock.Elapsed;
        _transitioning = true;
        _progress = 0;
        _context.RequestFrame(_advance);
    }

    void AdvanceTransition() {
        if (!_transitioning || Demand <= 0) return;
        var now = _context!.Clock.Elapsed;
        var seconds = Duration;
        if (_interrupted) seconds = Math.Min(seconds, .1);
        _progress += seconds > 0 ? (now - _lastTick).TotalSeconds / seconds : 1;
        _lastTick = now;
        if (_progress >= 1) {
            CompleteTransition();
            return;
        }
        _context.RequestFrame(_advance);
        InvalidateVisual();
        _context.InvalidatePresentation();
    }

    void CompleteTransition() {
        bool pending = _interrupted;
        EndTransition();
        InvalidateVisual();
        _context!.InvalidatePresentation();
        if (pending) Apply(_drivers!);
    }

    void EndTransition() {
        if (_transitioning) _context!.CancelFrame(_advance);
        _interrupted = _transitioning = false;
        _outgoing = null;
        _imageLease?.Dispose();
        _imageLease = null;
        _videoLease?.Release();
        _videoLease = null;
    }

    static Rect Fit(MediaElement element, Rect bounds, Size natural) {
        var size = element.Stretch.CalculateSize(bounds.Size, natural);
        var dx = bounds.Width - size.Width;
        var dy = bounds.Height - size.Height;
        double x = element.AlignmentX switch { AlignmentX.Left => 0, AlignmentX.Right => dx, _ => dx / 2 };
        double y = element.AlignmentY switch { AlignmentY.Top => 0, AlignmentY.Bottom => dy, _ => dy / 2 };
        return new Rect(new Point(x, y), size);
    }

    void DrawTransition(DrawingContext context, Rect bounds, MediaElement element, Bitmap current) {
        var transition = element.Transition;
        double p = _progress;
        p = transition.Easing switch {
            TransitionEasing.EaseIn => p * p,
            TransitionEasing.EaseOut => p * (2 - p),
            TransitionEasing.EaseInOut => p * p * (3 - 2 * p),
            _ => p
        };
        var from = Fit(element, bounds, _outgoingSize);
        var to = Fit(element, bounds, NaturalSize);
        if (transition.Kind is TransitionKind.Slide or TransitionKind.Push) {
            var distance = transition.Direction switch {
                TransitionDirection.Right => new Vector(bounds.Width, 0),
                TransitionDirection.Up => new Vector(0, -bounds.Height),
                TransitionDirection.Down => new Vector(0, bounds.Height),
                _ => new Vector(-bounds.Width, 0)
            };
            var shift = distance * p;
            var incoming = shift - distance;
            if (transition.Kind == TransitionKind.Push) {
                using var outgoingClip = context.PushClip(bounds.Translate(shift));
                context.DrawImage(_outgoing!, from.Translate(shift));
            } else {
                context.DrawImage(_outgoing!, from);
            }
            using var incomingClip = context.PushClip(bounds.Translate(incoming));
            context.DrawImage(current, to.Translate(incoming));
            return;
        }
        if (transition.Kind == TransitionKind.ZoomFade) {
            var scale = _transitionValues!.Get(MediaTransition.ScaleField, transition.Scale);
            var size = to.Size * (1 + (scale - 1) * (1 - p));
            to = to.CenterRect(new Rect(size));
        }
        // Source-over with two partial opacities leaks the background even for opaque frames.
        // Isolate additive premultiplied weights from whatever is behind the media element.
        using var layer = context.PushOpacityMask(Brushes.White, bounds);
        using (context.PushOpacity(1 - p)) context.DrawImage(_outgoing!, from);
        using var blend = context.PushRenderOptions(new RenderOptions { BitmapBlendingMode = BitmapBlendingMode.Plus });
        using (context.PushOpacity(p)) context.DrawImage(current, to);
    }
}
