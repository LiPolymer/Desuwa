using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Sources.Media;

internal readonly record struct ImageFrame(Bitmap? Current, Bitmap? Previous, double Progress, bool HasSource);

// A mounted view owns presentation requests and, only on manual pause, a private still.
internal sealed class ImagePresentation : IDisposable {
    readonly ImagePlaybackService _service;
    readonly ImagePlayback _playback;
    readonly ElementContext _context;
    readonly Control _view;
    readonly Action _present;
    readonly Action<ImageFrame>? _changed;
    ImageFrame? _frozen;
    bool _measure;
    bool _disposed;

    internal ImagePresentation(ImagePlaybackService service, ImagePlayback playback, ElementContext context, Control view, Action<ImageFrame>? changed) {
        _changed = changed;
        _service = service;
        _playback = playback;
        _context = context;
        _view = view;
        _present = Present;
        context.PresentationChanged += PresentationChanged;
        view.AttachedToVisualTree += AttachmentChanged;
        view.DetachedFromVisualTree += AttachmentChanged;
        OptionsChanged();
    }

    internal bool Active { get; private set; }
    internal double Demand => Active ? _context.PresentationRate : 0;
    internal ImagePlayback Playback => _playback;
    internal ImageFrame Frame => _frozen ?? _playback.Frame;

    void AttachmentChanged(object? sender, VisualTreeAttachmentEventArgs e) => PresentationChanged();

    internal void PresentationChanged() {
        if (_disposed)
            return;
        if (!_context.IsExplicitlyPaused)
            Thaw();
        // A modifier can detach this view without detaching the entire surface.
        bool active = _context.IsPresenting && TopLevel.GetTopLevel(_view) != null;
        if (active == Active && !_context.IsExplicitlyPaused) {
            _playback.UpdateDemand();
            return;
        }
        Active = active;
        if (!Active)
            _context.CancelFrame(_present);
        _playback.UpdateDemand();
        if (Active)
            SourceChanged();
    }

    internal void OptionsChanged() {
        if (_playback.Owner is MediaElement image)
            RenderOptions.SetBitmapInterpolationMode(_view, image.InterpolationMode);
        _view.InvalidateVisual();
    }

    internal void SourceChanged() {
        _context.CancelFrame(_present);
        _measure = _changed == null;
        _changed?.Invoke(Frame);
        Present();
    }

    internal void Request(bool measure) {
        // A brush must stop referencing the old bitmap before the decoder releases it.
        _changed?.Invoke(Frame);
        if (!Active)
            return;
        _measure |= measure && _changed == null;
        _context.RequestFrame(_present);
    }

    void Present() {
        if (_disposed || !Active)
            return;
        if (_measure) {
            _view.InvalidateMeasure();
            _measure = false;
        }
        _view.InvalidateVisual();
        _context.InvalidatePresentation();
        if (_playback.Fading)
            _context.RequestFrame(_present);
    }

    internal void FreezeIfPaused() {
        if (!_context.IsExplicitlyPaused || _frozen != null || TopLevel.GetTopLevel(_view) == null)
            return;
        var frame = _playback.Frame;
        _frozen = new ImageFrame(frame.Current == null ? null : FrameSnapshot.Copy(frame.Current),
            frame.Previous == null ? null : FrameSnapshot.Copy(frame.Previous), frame.Progress, frame.HasSource);
        _changed?.Invoke(Frame);
        // Replace retained drawing commands, too: a shared WriteableBitmap can still change.
        _view.InvalidateVisual();
        _context.InvalidatePresentation();
    }

    void Thaw() {
        _frozen?.Current?.Dispose();
        _frozen?.Previous?.Dispose();
        _frozen = null;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _context.PresentationChanged -= PresentationChanged;
        _view.AttachedToVisualTree -= AttachmentChanged;
        _view.DetachedFromVisualTree -= AttachmentChanged;
        _context.CancelFrame(_present);
        Thaw();
        _service.Release(this);
    }
}
