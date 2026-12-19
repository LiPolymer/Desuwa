using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Sources.Media;

internal sealed class ImagePlaybackService : IDisposable {
    readonly Dictionary<Element, ImagePlayback> _players = new(ReferenceEqualityComparer.Instance);

    internal static ImagePresentation Acquire(ElementContext context, Control view) {
        var service = context.Services.GetService(typeof(ImagePlaybackService)) as ImagePlaybackService
            ?? throw new InvalidOperationException("Images require the session ImagePlaybackService.");
        if (!service._players.TryGetValue(context.Element, out var playback)) {
            playback = new ImagePlayback(context);
            service._players.Add(context.Element, playback);
        }
        var presentation = new ImagePresentation(service, playback, context, view);
        playback.Attach(presentation);
        return presentation;
    }

    internal void Release(Element element, ImagePresentation presentation) {
        var playback = _players[element];
        if (playback.Detach(presentation)) {
            _players.Remove(element);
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
    readonly Element _model;
    readonly IServiceProvider _services;
    readonly SceneClock _clock;
    readonly bool _preview;
    readonly List<ImagePresentation> _views = [];
    SceneWakeup? _wakeup;
    AnimatedBitmapPlayer? _current;
    AnimatedBitmapPlayer? _previous;
    string? _slidePath;
    bool _multiple;
    bool _loaded;
    bool _running;
    TimeSpan _stoppedAt;
    TimeSpan _offset;
    TimeSpan _frameTime;
    TimeSpan _phaseStart;
    TimeSpan _fadeDuration;
    double _speed = 1;

    internal ImagePlayback(ElementContext context) {
        _model = context.Element;
        _services = context.Services;
        _clock = context.Clock;
        _preview = context.Purpose == ScenePurpose.Preview;
        _model.PropertyChanged += OnChanged;
        if (_model is SlideshowElement slideshow)
            slideshow.SkipRequested += Skip;
    }

    // An element (or its parent) can be disabled while the session clock continues.
    TimeSpan Now => _running ? _clock.Elapsed - _offset : _stoppedAt;
    TimeSpan Interval => TimeSpan.FromSeconds(_preview ? SlideshowElement.MinIntervalSeconds : ((SlideshowElement)_model).IntervalSeconds);
    double Progress => Fading ? Math.Min(1, (Now - _phaseStart) / _fadeDuration) : 1;
    internal bool Fading => _previous != null;
    internal ImageFrame Frame => new(_current?.Bitmap, _previous?.Bitmap, Progress,
        (_model is ImageElement image ? image.Source : ((SlideshowElement)_model).Source) is not null);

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
        bool active = _views.Exists(static view => view.Active);
        if (!active) {
            if (_running) {
                _stoppedAt = Now;
                _running = false;
                _wakeup?.Cancel();
            }
            return;
        }
        if (!_running) {
            _offset = _clock.Elapsed - _stoppedAt;
            _running = true;
            if (!_loaded)
                Reload();
            else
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
            case nameof(ImageElement.Source):
                if (_loaded)
                    FreezePaused();
                Reload();
                foreach (var view in _views)
                    view.SourceChanged();
                break;
            case nameof(ImageElement.IsPlaying):
            case nameof(ImageElement.PlaybackSpeed):
                // Settle exactly the part of this frame played at the old speed.
                bool changed = AdvanceImages(Now);
                _speed = Speed((ImageElement)_model);
                if (_running && _speed > 0 && _current is { IsAnimated: true })
                    FreezePaused();
                Schedule();
                if (changed)
                    Publish();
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
        if (_running) {
            if (_model is ImageElement image) {
                _speed = Speed(image);
                if (image.Source.Resolve(_services) is { } path)
                    AnimatedBitmapPlayer.TryLoad(path, out _current);
                _frameTime = Now;
            } else {
                LoadSlide((SlideshowElement)_model, first: true);
            }
            Schedule();
        }
        if (_model is ImageElement source)
            source.SetFrameCount(_current?.FrameCount ?? 0);
    }

    void Skip() {
        if (!_loaded || _views.Count == 0)
            return;
        AdvanceImages(Now);
        LoadSlide((SlideshowElement)_model, first: false);
        Schedule();
        Publish(measure: true);
    }

    void LoadSlide(SlideshowElement slideshow, bool first) {
        if (!first)
            FreezePaused();
        var files = MediaFiles.ScanImages(slideshow.Source.Resolve(_services));
        _multiple = files.Length > 1;
        AnimatedBitmapPlayer? next = null;
        string? path = null;
        if (files.Length != 0) {
            // A rescan can reorder the list. Exclude the actual current file from shuffle.
            int index = _slidePath == null ? -1 : Array.BinarySearch(files, _slidePath, StringComparer.OrdinalIgnoreCase);
            int start = index < 0 ? ~index : index + 1;
            if (slideshow.Shuffle && _multiple) {
                start = Random.Shared.Next(index < 0 ? files.Length : files.Length - 1);
                if (index >= 0 && start >= index)
                    start++;
            }
            for (int i = 0; i < files.Length; i++) {
                int candidate = (start + i) % files.Length;
                if (candidate != index && AnimatedBitmapPlayer.TryLoad(files[candidate], out next)) {
                    path = files[candidate];
                    break;
                }
            }
            if (next == null && index >= 0 && AnimatedBitmapPlayer.TryLoad(files[index], out next))
                path = files[index];
        }
        _previous?.Dispose();
        _previous = null;
        if (_current != null && next != null && slideshow.TransitionMs > 0) {
            _previous = _current;
            _fadeDuration = TimeSpan.FromMilliseconds(slideshow.TransitionMs);
        } else {
            _current?.Dispose();
        }
        _current = next;
        _slidePath = path;
        _frameTime = _phaseStart = Now;
    }

    void EndFade() {
        _previous!.Dispose();
        _previous = null;
        _phaseStart += _fadeDuration;
    }

    bool AdvanceImages(TimeSpan now) {
        var elapsed = now - _frameTime;
        _frameTime = now;
        bool changed = _current?.Advance(elapsed, _speed) == true;
        return _previous?.Advance(elapsed, 1) == true || changed;
    }

    void Wake() {
        var now = Now;
        bool changed = AdvanceImages(now);
        if (Fading && now - _phaseStart >= _fadeDuration) {
            EndFade();
            changed = true;
        }
        bool switchSlide = !Fading && _multiple && now - _phaseStart >= Interval;
        if (switchSlide)
            LoadSlide((SlideshowElement)_model, first: false);
        Schedule();
        if (changed || switchSlide)
            Publish(switchSlide);
    }

    // One alarm covers both GIFs and the next phase boundary. Only the views animate a fade.
    void Schedule() {
        if (!_running)
            return;
        var deadline = Fading ? _phaseStart + _fadeDuration : _multiple ? _phaseStart + Interval : TimeSpan.MaxValue;
        if (_speed > 0 && _current is { IsAnimated: true }) {
            var next = _frameTime + _current.Remaining(_speed);
            if (next < deadline)
                deadline = next;
        }
        if (_previous is { IsAnimated: true }) {
            var next = _frameTime + _previous.Remaining(1);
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
        _current?.Dispose();
        _current = null;
        _previous?.Dispose();
        _previous = null;
        _slidePath = null;
        _multiple = false;
    }

    public void Dispose() {
        _model.PropertyChanged -= OnChanged;
        if (_model is SlideshowElement slideshow)
            slideshow.SkipRequested -= Skip;
        _wakeup?.Dispose();
        ReleaseImages();
    }
}
