using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Desuwa.Framework.Runtime;

internal sealed class FramePacer(SceneScheduler scheduler, bool paused, Action presentationChanged) : IDisposable {
    const int MinTargetFps = 5;
    const int MaxTargetFps = 240;
    const int DefaultTargetFps = 60;
    const double MinDisplayRefreshRateHz = 15.0;
    const double MaxDisplayRefreshRateHz = 1000.0;
    const double DefaultDisplayRefreshRateHz = 60.0;
    const double VSyncMatchTolerance = 1.02;
    const double MaxDeadlineToleranceRatio = 0.25;
    static readonly TimeSpan MaxFrameDelta = TimeSpan.FromMilliseconds(100);

    readonly record struct Request(ElementContext Owner, Action Callback);
    List<Request> _requests = [];
    List<Request> _delivering = [];
    Visual? _surface;
    List<Visual>? _visibilityPath;
    EventHandler<AvaloniaPropertyChangedEventArgs>? _visibilityChanged;
    Action<TimeSpan>? _tick;
    TimeSpan _lastTick;
    TimeSpan _deadline;
    bool _followVSync;
    int _targetFps = DefaultTargetFps;
    FrameRateMode _frameRateMode = FrameRateMode.Fixed;
    double _displayRefreshRateHz = DefaultDisplayRefreshRateHz;
    bool _isPaused = paused;

    internal TopLevel? TopLevel { get; private set; }
    internal long DeliveredFrames { get; private set; }
    internal bool IsRunning => IsPresenting && _tick != null;
    internal bool IsPresenting { get; private set; }
    internal double PresentationRate => _frameRateMode == FrameRateMode.Fixed
        ? Math.Min(_targetFps, _displayRefreshRateHz) : _displayRefreshRateHz;
    internal TimeSpan NextFrame {
        get {
            if (!IsPresenting || (_tick == null && _requests.Count == 0))
                return TimeSpan.MaxValue;
            return _followVSync && _tick != null ? TimeSpan.Zero : _deadline;
        }
    }

    internal bool IsPaused {
        get => _isPaused;
        set {
            _isPaused = value;
            UpdateVisibility();
        }
    }

    internal int TargetFps {
        get => _targetFps;
        set {
            var clamped = Math.Clamp(value, MinTargetFps, MaxTargetFps);
            if (_targetFps == clamped)
                return;
            _targetFps = clamped;
            RateChanged();
        }
    }

    internal FrameRateMode FrameRateMode {
        get => _frameRateMode;
        set {
            if (_frameRateMode == value)
                return;
            _frameRateMode = value;
            RateChanged();
        }
    }

    internal double DisplayRefreshRateHz {
        get => _displayRefreshRateHz;
        set {
            var clamped = double.IsFinite(value)
                ? Math.Clamp(value, MinDisplayRefreshRateHz, MaxDisplayRefreshRateHz)
                : DefaultDisplayRefreshRateHz;
            if (_displayRefreshRateHz == clamped)
                return;
            _displayRefreshRateHz = clamped;
            RateChanged();
        }
    }

    void RateChanged() {
        _followVSync = false;
        _deadline = TimeSpan.Zero;
        presentationChanged();
        scheduler.Reschedule();
    }

    internal event Action<TimeSpan>? Tick {
        add {
            var first = _tick == null;
            _tick += value;
            if (first && _tick != null) {
                _lastTick = scheduler.Clock.Elapsed;
                scheduler.Reschedule();
            }
        }
        remove {
            _tick -= value;
            if (_tick == null)
                scheduler.Reschedule();
        }
    }

    internal void RequestFrame(ElementContext owner, Action callback) {
        var request = new Request(owner, callback);
        if (!owner.IsPresenting || _requests.Contains(request))
            return;
        _requests.Add(request);
        if (_requests.Count == 1 && _tick == null)
            scheduler.Reschedule();
    }

    internal void CancelFrame(ElementContext owner, Action? callback = null) {
        int before = _requests.Count;
        for (int i = before - 1; i >= 0; i--) {
            if (_requests[i].Owner == owner && (callback == null || _requests[i].Callback == callback))
                _requests.RemoveAt(i);
        }
        // A callback can cancel another request or unmount its owner during delivery.
        for (int i = 0; i < _delivering.Count; i++) {
            if (_delivering[i].Owner == owner && (callback == null || _delivering[i].Callback == callback))
                _delivering[i] = default;
        }
        if (before != 0 && _requests.Count == 0 && _tick == null)
            scheduler.Reschedule();
    }

    internal void Attach(Visual surface) {
        _surface = surface;
        TopLevel = TopLevel.GetTopLevel(surface);
        _visibilityPath ??= [];
        _visibilityChanged ??= OnVisibilityChanged;
        for (Visual? visual = surface; visual != null; visual = visual.GetVisualParent()) {
            _visibilityPath.Add(visual);
            visual.PropertyChanged += _visibilityChanged;
        }
        UpdateVisibility();
    }

    internal void Detach() {
        if (_visibilityPath != null) {
            foreach (var visual in _visibilityPath)
                visual.PropertyChanged -= _visibilityChanged;
            _visibilityPath.Clear();
        }
        _surface = null;
        TopLevel = null;
        UpdateVisibility();
    }

    void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateVisibility();
    }

    void UpdateVisibility() {
        bool active = !_isPaused && _surface is { IsEffectivelyVisible: true } && TopLevel != null &&
                      TopLevel is not Window { WindowState: WindowState.Minimized };
        if (IsPresenting == active)
            return;
        IsPresenting = active;
        if (active) {
            _deadline = TimeSpan.Zero;
            _lastTick = scheduler.Clock.Elapsed;
        } else {
            _requests.Clear();
            _delivering.Clear();
        }
        scheduler.UpdateVisibility();
        presentationChanged();
    }

    TimeSpan Period => _frameRateMode switch {
        FrameRateMode.Unlimited => TimeSpan.Zero,
        FrameRateMode.VSync => TimeSpan.FromSeconds(1 / _displayRefreshRateHz),
        _ => TimeSpan.FromSeconds(1.0 / _targetFps)
    };

    internal void Deliver(TimeSpan now, TimeSpan compositorInterval) {
        // An earlier surface's callback can hide this surface or cancel all its work.
        if (!IsPresenting || (_requests.Count == 0 && (_tick == null || now <= _lastTick)))
            return;

        // Follow a continuous VSync animation directly with another compositor
        // request. If that pulse is too early for this screen, wait out the gap.
        _followVSync = false;
        var period = Period;
        if (_frameRateMode == FrameRateMode.VSync && period <= compositorInterval * VSyncMatchTolerance) {
            _deadline = TimeSpan.Zero;
        } else {
            var tolerance = period * MaxDeadlineToleranceRatio;
            if (compositorInterval > TimeSpan.Zero && compositorInterval / 2 < tolerance)
                tolerance = compositorInterval / 2;
            if (_deadline - now > tolerance)
                return;
            _deadline = _deadline == TimeSpan.Zero || _deadline + period <= now ? now + period : _deadline + period;
        }
        _followVSync = _frameRateMode == FrameRateMode.VSync && _tick != null;
        DeliveredFrames++;
        if (_requests.Count != 0) {
            (_delivering, _requests) = (_requests, _delivering);
            for (int i = 0; i < _delivering.Count; i++) {
                var request = _delivering[i];
                if (request.Owner is { IsPresenting: true })
                    request.Callback();
            }
            _delivering.Clear();
        }
        if (IsRunning && now > _lastTick) {
            var elapsed = now - _lastTick;
            _lastTick = now;
            _tick!.Invoke(elapsed > MaxFrameDelta ? MaxFrameDelta : elapsed);
        }
    }

    public void Dispose() {
        _tick = null;
        Detach();
    }
}
