using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Sources.Media;

internal sealed class ImagePlaybackService : IDisposable {
    // Two components never share a timeline. Mirrors of one component may resolve different driven sources.
    readonly Dictionary<(ModelNode, ResourceReference?), ImagePlayback> _players = [];

    internal static ImagePresentation Acquire(ElementContext context, Control view, ResourceReference? source = null,
        ModelNode? owner = null, Action<ImageFrame>? changed = null) {
        var service = context.Services.Require<ImagePlaybackService>();
        owner ??= context.Element;
        var key = (owner, source);
        if (!service._players.TryGetValue(key, out var playback)) {
            playback = new ImagePlayback(context, owner, source);
            service._players.Add(key, playback);
        }
        var presentation = new ImagePresentation(service, playback, context, view, changed);
        playback.Attach(presentation);
        return presentation;
    }

    internal void Release(ImagePresentation presentation) {
        var playback = presentation.Playback;
        if (playback.Detach(presentation)) {
            _players.Remove((playback.Owner, playback.Source));
            playback.Dispose();
        }
    }

    public void Dispose() {
        foreach (var playback in _players.Values)
            playback.Dispose();
        _players.Clear();
    }
}

// One content timeline per model, independent of every surface's frame rate and attachment order.
internal sealed class ImagePlayback : IDisposable {
    readonly ModelNode _model;
    internal ModelNode Owner => _model;
    readonly IImageResourceService _images;
    readonly IServiceProvider _services;
    readonly SceneClock _clock;
    readonly bool _preview;
    readonly List<ImagePresentation> _views = [];
    SceneWakeup? _wakeup;
    IImagePlayback? _current;
    IImagePlayback? _previous;
    string? _slidePath;
    bool _multiple;
    bool _loaded;
    CancellationTokenSource? _load;
    TimeSpan _minimumInterval;
    internal bool Loading => _load != null;
    internal int FrameCount => _current?.FrameCount ?? 0;
    internal bool Animated => _current?.IsAnimated == true || _previous?.IsAnimated == true;
    internal long Published { get; private set; }
    internal long DecodeTicks { get; private set; }
    bool _running;
    TimeSpan _stoppedAt;
    TimeSpan _offset;
    TimeSpan _frameTime;
    TimeSpan _phaseStart;
    TimeSpan _fadeDuration;
    double _speed = 1;

    internal ResourceReference? Source { get; }

    internal ImagePlayback(ElementContext context, ModelNode owner, ResourceReference? source) {
        Source = source;
        _model = owner;
        _images = context.Services.Require<IImageResourceService>();
        _services = context.Services;
        _clock = context.Clock;
        _preview = context.Purpose == ScenePurpose.Preview;
        if (owner is ImageElement or SlideshowElement) owner.PropertyChanged += OnChanged;
        if (_model is SlideshowElement slideshow)
            slideshow.SkipRequested += Skip;
    }

    // An element (or its parent) can be disabled while the session clock continues.
    TimeSpan Now => _running ? _clock.Elapsed - _offset : _stoppedAt;
    TimeSpan Interval => TimeSpan.FromSeconds(_preview ? SlideshowElement.MinIntervalSeconds : ((SlideshowElement)_model).IntervalSeconds);
    double Progress => Fading ? Math.Min(1, (Now - _phaseStart) / _fadeDuration) : 1;
    internal bool Fading => _previous != null;
    internal ImageFrame Frame => new(_current?.Bitmap, _previous?.Bitmap, Progress,
        Source != null || _model is SlideshowElement { Source: not null });

    internal void Attach(ImagePresentation view) {
        _views.Add(view);
        view.PresentationChanged();
    }

    internal bool Detach(ImagePresentation view) {
        _views.Remove(view);
        if (_views.Count == 0)
            return true;
        UpdateDemand();
        return false;
    }

    internal void UpdateDemand() {
        double rate = 0;
        foreach (var view in _views)
            rate = Math.Max(rate, view.Demand);
        if (rate == 0) {
            if (_running) {
                _stoppedAt = Now;
                _running = false;
                _wakeup?.Cancel();
            }
            return;
        }
        var interval = TimeSpan.FromSeconds(1 / rate);
        bool rateChanged = interval != _minimumInterval;
        _minimumInterval = interval;
        if (!_running) {
            _offset = _clock.Elapsed - _stoppedAt;
            _running = true;
            if (!_loaded)
                Reload();
            else
                Schedule();
        } else if (rateChanged) {
            Schedule();
        }
        if (Fading || _current is { IsAnimated: true } && _speed > 0)
            FreezePaused();
    }

    void FreezePaused() {
        foreach (var view in _views)
            view.FreezeIfPaused();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (_views.Count == 0)
            return;
        switch (e.PropertyName) {
            case nameof(SlideshowElement.Source) when _model is SlideshowElement:
                if (_loaded)
                    FreezePaused();
                Reload();
                foreach (var view in _views)
                    view.SourceChanged();
                break;
            case nameof(ImageElement.IsPlaying):
            case nameof(ImageElement.PlaybackSpeed):
                // Settle exactly the part of this frame played at the old speed.
                AdvanceImages(Now);
                _speed = Speed((ImageElement)_model);
                if (_running && _speed > 0 && _current is { IsAnimated: true })
                    FreezePaused();
                Schedule();
                break;
            case nameof(SlideshowElement.IntervalSeconds):
                Schedule();
                break;
            case nameof(SlideshowElement.TransitionMs) when Fading:
                var duration = TimeSpan.FromMilliseconds(((SlideshowElement)_model).TransitionMs);
                _phaseStart = Now - duration * Progress;
                _fadeDuration = duration;
                if (duration == TimeSpan.Zero)
                    EndFade();
                Schedule();
                Publish();
                break;
            case nameof(ImageElement.InterpolationMode):
            case nameof(ImageElement.Stretch):
            case nameof(ImageElement.AlignmentX):
            case nameof(ImageElement.AlignmentY):
                foreach (var view in _views)
                    view.OptionsChanged();
                break;
        }
    }

    static double Speed(ImageElement image) => image.IsPlaying ? image.PlaybackSpeed : 0;

    void Reload() {
        _wakeup?.Cancel();
        ReleaseImages();
        _loaded = _running;
        if (_model is ImageElement image) {
            _speed = Speed(image);
            image.SetFrameCount(0);
        }
        if (_running)
            BeginLoad();
    }

    void Skip() {
        if (_loaded && _views.Count != 0)
            BeginLoad();
    }

    readonly record struct LoadedImage(IImagePlayback? Player, string? Path, bool Multiple);

    async Task<LoadedImage> LoadSlide(string folder, string? previous, bool shuffle, CancellationToken token) {
        var files = await Task.Run(() => MediaFiles.ScanImages(folder), token);
        if (files.Length == 0)
            return default;
        // A rescan can reorder the list. Exclude the current path, not its old index.
        int index = previous == null ? -1 : Array.BinarySearch(files, previous, StringComparer.OrdinalIgnoreCase);
        int start = index < 0 ? ~index : index + 1;
        if (shuffle && files.Length > 1) {
            start = Random.Shared.Next(index < 0 ? files.Length : files.Length - 1);
            if (start >= index && index >= 0)
                start++;
        }
        for (int i = 0; i < files.Length; i++) {
            token.ThrowIfCancellationRequested();
            int candidate = (start + i) % files.Length;
            if (candidate != index && await _images.OpenAsync(new FileReference.External(files[candidate]), token) is { } player)
                return new(player, files[candidate], files.Length > 1);
        }
        token.ThrowIfCancellationRequested();
        return index >= 0 ? new(await _images.OpenAsync(new FileReference.External(files[index]), token), files[index], files.Length > 1)
            : new(null, null, files.Length > 1);
    }

    async void BeginLoad() {
        _load?.Cancel();
        _load = null;
        var slide = _model as SlideshowElement;
        var path = slide?.Source.Resolve(_services);
        if (Source == null && string.IsNullOrEmpty(path)) {
            _multiple = false;
            return;
        }
        var previous = _slidePath;
        bool shuffle = slide?.Shuffle == true;
        using var request = _load = new CancellationTokenSource();
        var token = request.Token;
        LoadedImage result;
        try {
            result = Source != null
                ? new LoadedImage(await _images.OpenAsync(Source, token), null, false)
                : await LoadSlide(path!, previous, shuffle, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return;
        }
        if (token.IsCancellationRequested) {
            result.Player?.Dispose();
            return;
        }
        _load = null;
        FreezePaused();
        _previous?.Dispose();
        _previous = null;
        if (_current != null && result.Player != null && slide is { TransitionMs: > 0 }) {
            _previous = _current;
            _fadeDuration = TimeSpan.FromMilliseconds(slide.TransitionMs);
        } else {
            _current?.Dispose();
        }
        _current = result.Player;
        if (_current != null)
            _current.FrameReady += OnFrameReady;
        _multiple = result.Multiple;
        _slidePath = result.Path;
        _frameTime = _phaseStart = Now;
        if (_model is ImageElement image)
            image.SetFrameCount(_current?.FrameCount ?? 0);
        Schedule();
        Publish(measure: true);
    }

    void OnFrameReady(long decodeTicks) {
        DecodeTicks += decodeTicks;
        Published++;
        if (_running)
            Publish();
    }

    void EndFade() {
        _previous!.Dispose();
        _previous = null;
        _phaseStart += _fadeDuration;
    }

    void AdvanceImages(TimeSpan now) {
        var elapsed = now - _frameTime;
        _frameTime = now;
        _current?.Advance(elapsed, _speed);
        _previous?.Advance(elapsed, 1);
    }

    void Wake() {
        var now = Now;
        AdvanceImages(now);
        if (Fading && now - _phaseStart >= _fadeDuration) {
            EndFade();
            Publish();
        }
        if (!Fading && !Loading && _multiple && now - _phaseStart >= Interval)
            BeginLoad();
        Schedule();
    }

    // One alarm covers both GIFs and the next phase boundary. Only the views animate a fade.
    void Schedule() {
        if (!_running)
            return;
        var deadline = Fading ? _phaseStart + _fadeDuration :
            _multiple && !Loading ? _phaseStart + Interval : TimeSpan.MaxValue;
        var remaining = _speed > 0 && _current is { IsAnimated: true }
            ? _current.Remaining(_speed) : TimeSpan.MaxValue;
        if (_previous is { IsAnimated: true }) {
            var previous = _previous.Remaining(1);
            if (previous < remaining)
                remaining = previous;
        }
        if (remaining != TimeSpan.MaxValue) {
            var next = _frameTime + (remaining < _minimumInterval ? _minimumInterval : remaining);
            if (next < deadline)
                deadline = next;
        }
        if (deadline == TimeSpan.MaxValue) {
            _wakeup?.Cancel();
            return;
        }
        _wakeup ??= _clock.CreateWakeup(Wake);
        _wakeup.Schedule(deadline - Now);
    }

    void Publish(bool measure = false) {
        foreach (var view in _views)
            view.Request(measure);
    }

    void ReleaseImages() {
        _load?.Cancel();
        _load = null;
        _multiple = false;
        _current?.Dispose();
        _current = null;
        _previous?.Dispose();
        _previous = null;
        _slidePath = null;
        _multiple = false;
    }

    public void Dispose() {
        if (_model is ImageElement or SlideshowElement) _model.PropertyChanged -= OnChanged;
        if (_model is SlideshowElement slideshow)
            slideshow.SkipRequested -= Skip;
        _wakeup?.Dispose();
        ReleaseImages();
    }
}
