using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Avalonia.Media.Imaging;

namespace Desuwa.CorePlugin.Sources.Media;

internal sealed class ImagePlaybackService : IDisposable {
    // Two components never share a timeline. Mirrors of one component may resolve different driven sources.
    readonly Dictionary<(ModelNode, ResourceReference?), ImagePlayback> _players = [];

    internal static ImagePresentation Acquire(ElementContext context, Control view, ResourceReference? source = null,
        ModelNode? owner = null, Action<Bitmap?>? changed = null, Action? ready = null) {
        var service = context.Services.Require<ImagePlaybackService>();
        owner ??= context.Element;
        var key = (owner, source);
        if (!service._players.TryGetValue(key, out var playback)) {
            playback = new ImagePlayback(context, owner, source);
            service._players.Add(key, playback);
        }
        var presentation = new ImagePresentation(service, playback, context, view, changed, ready);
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
    readonly SceneClock _clock;
    readonly List<ImagePresentation> _views = [];
    SceneWakeup? _wakeup;
    IImagePlayback? _current;
    bool _loaded;
    CancellationTokenSource? _load;
    TimeSpan _minimumInterval;
    internal bool Loading => _load != null;
    internal int FrameCount => _current?.FrameCount ?? 0;
    internal bool Animated => _current?.IsAnimated == true;
    internal long Published { get; private set; }
    internal long DecodeTicks { get; private set; }
    bool _running;
    TimeSpan _stoppedAt;
    TimeSpan _offset;
    TimeSpan _frameTime;
    double _speed = 1;

    internal ResourceReference? Source { get; }

    internal ImagePlayback(ElementContext context, ModelNode owner, ResourceReference? source) {
        Source = source;
        _model = owner;
        _images = context.Services.Require<IImageResourceService>();
        _clock = context.Clock;
        if (owner is MediaElement) owner.PropertyChanged += OnChanged;
    }

    // An element (or its parent) can be disabled while the session clock continues.
    TimeSpan Now => _running ? _clock.Elapsed - _offset : _stoppedAt;
    internal Bitmap? Frame => _current?.Bitmap;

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
                BeginLoad();
            else
                Schedule();
        } else if (rateChanged) {
            Schedule();
        }
        if (_current is { IsAnimated: true } && _speed > 0)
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
            case nameof(MediaElement.InterpolationMode):
            case nameof(MediaElement.Stretch):
            case nameof(MediaElement.AlignmentX):
            case nameof(MediaElement.AlignmentY):
                foreach (var view in _views)
                    view.OptionsChanged();
                break;
        }
    }

    bool _loop = true;

    internal void Configure(PlaybackOptions options) {
        var speed = options.Playing ? options.Speed : 0;
        if (_speed == speed && _loop == options.Loop) return;
        AdvanceImages(Now);
        _speed = speed;
        _loop = options.Loop;
        if (_current != null) _current.IsLooping = _loop;
        if (_running && _speed > 0 && _current is { IsAnimated: true }) FreezePaused();
        Schedule();
    }

    async void BeginLoad() {
        _loaded = true;
        if (Source == null) return;
        using var request = _load = new CancellationTokenSource();
        var token = request.Token;
        IImagePlayback? result;
        try {
            result = await _images.OpenAsync(Source, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return;
        }
        if (token.IsCancellationRequested) {
            result?.Dispose();
            return;
        }
        _load = null;
        _current = result;
        if (result != null) {
            result.IsLooping = _loop;
            result.FrameReady += OnFrameReady;
        }
        _frameTime = Now;
        if (_model is MediaElement image) {
            image.SetFrameCount(FrameCount);
            if (result == null) image.SetMetadata(0, 0, 0, "无法读取图片");
        }
        Schedule();
        Publish(measure: true);
    }

    void OnFrameReady(long decodeTicks) {
        DecodeTicks += decodeTicks;
        Published++;
        if (_running)
            Publish();
    }

    void AdvanceImages(TimeSpan now) {
        var elapsed = now - _frameTime;
        _frameTime = now;
        _current?.Advance(elapsed, _speed);
    }

    void Wake() {
        AdvanceImages(Now);
        Schedule();
    }

    void Schedule() {
        var remaining = _running && _speed > 0 && _current is { IsAnimated: true }
            ? _current.Remaining(_speed) : TimeSpan.MaxValue;
        if (remaining == TimeSpan.MaxValue) {
            _wakeup?.Cancel();
            return;
        }
        var delay = remaining < _minimumInterval ? _minimumInterval : remaining;
        _wakeup ??= _clock.CreateWakeup(Wake);
        _wakeup.Schedule(_frameTime + delay - Now);
    }

    void Publish(bool measure = false) {
        foreach (var view in _views)
            view.Request(measure);
    }

    public void Dispose() {
        if (_model is MediaElement) _model.PropertyChanged -= OnChanged;
        _wakeup?.Dispose();
        _load?.Cancel();
        _load = null;
        _current?.Dispose();
        _current = null;
    }
}
