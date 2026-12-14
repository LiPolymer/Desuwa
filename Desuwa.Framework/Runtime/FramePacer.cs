using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Desuwa.Framework.Runtime;

internal sealed class FramePacer(bool paused) : IDisposable {
    const int MinTargetFps = 5;
    const int MaxTargetFps = 240;
    const int DefaultTargetFps = 60;
    const double MinDisplayRefreshRateHz = 15.0;
    const double MaxDisplayRefreshRateHz = 1000.0;
    const double DefaultDisplayRefreshRateHz = 60.0;
    const double VSyncMatchTolerance = 1.02;
    const double MaxDeadlineToleranceRatio = 0.25;
    const double CompositorIntervalEmaAlpha = 0.15;
    static readonly double SecondsPerTick = 1.0 / Stopwatch.Frequency;
    static readonly TimeSpan MaxFrameDelta = TimeSpan.FromMilliseconds(100);

    Visual? _surface;
    TopLevel? _topLevel;
    List<Visual>? _visibilityPath;
    EventHandler<AvaloniaPropertyChangedEventArgs>? _visibilityChanged;
    Action<TimeSpan>? _tick;
    Action<TimeSpan>? _callback;
    long _generation;
    long _clockOrigin;
    long _lastTickTimestamp;
    double? _lastCallbackTimeSeconds;
    double _compositorFrameSeconds;
    double? _nextTickTimeSeconds;
    int _targetFps = DefaultTargetFps;
    FrameRateMode _frameRateMode = FrameRateMode.Fixed;
    double _displayRefreshRateHz = DefaultDisplayRefreshRateHz;
    bool _isPaused = paused;

    internal long DeliveredFrames { get; private set; }
    internal bool IsRunning => _callback != null;

    internal bool IsPaused {
        get => _isPaused;
        set {
            _isPaused = value;
            UpdateLoop();
        }
    }

    internal int TargetFps {
        get => _targetFps;
        set {
            var clamped = Math.Clamp(value, MinTargetFps, MaxTargetFps);
            if (_targetFps == clamped)
                return;
            _targetFps = clamped;
            _nextTickTimeSeconds = null;
        }
    }

    internal FrameRateMode FrameRateMode {
        get => _frameRateMode;
        set {
            if (_frameRateMode == value)
                return;
            _frameRateMode = value;
            _nextTickTimeSeconds = null;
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
            ResetPacing();
        }
    }

    internal event Action<TimeSpan>? Tick {
        add {
            var first = _tick == null;
            _tick += value;
            if (first)
                UpdateLoop();
        }
        remove {
            _tick -= value;
            if (_tick == null)
                UpdateLoop();
        }
    }

    internal void Attach(Visual surface) {
        _surface = surface;
        _topLevel = TopLevel.GetTopLevel(surface);
        UpdateLoop();
    }

    internal void Detach() {
        _surface = null;
        _topLevel = null;
        UpdateLoop();
    }

    void UpdateLoop() {
        if (_surface == null || _topLevel == null || _isPaused || _tick == null) {
            _callback = null;
            if (_visibilityPath is { Count: > 0 }) {
                foreach (var visual in _visibilityPath)
                    visual.PropertyChanged -= _visibilityChanged;
                _visibilityPath.Clear();
            }
            return;
        }

        // Effective visibility has no public change event. Keep the exact path for
        // cleanup: an ancestor may already have lost its parent during detach.
        if (_visibilityPath is not { Count: > 0 }) {
            _visibilityPath ??= [];
            _visibilityChanged ??= OnVisibilityChanged;
            for (Visual? visual = _surface; visual != null; visual = visual.GetVisualParent()) {
                _visibilityPath.Add(visual);
                visual.PropertyChanged += _visibilityChanged;
            }
        }

        if (!_surface.IsEffectivelyVisible || _topLevel is Window { WindowState: WindowState.Minimized }) {
            _callback = null;
            return;
        }
        if (_callback != null)
            return;

        ResetPacing();
        _clockOrigin = _lastTickTimestamp = Stopwatch.GetTimestamp();
        // Requests cannot be cancelled. A new generation supersedes pending callbacks,
        // including when a listener stops and restarts the loop during a tick.
        var generation = ++_generation;
        _callback = _ => OnAnimationFrame(generation);
        _topLevel.RequestAnimationFrame(_callback);
    }

    void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
            UpdateLoop();
    }

    void ResetPacing() {
        _nextTickTimeSeconds = null;
        _lastCallbackTimeSeconds = null;
        _compositorFrameSeconds = 0;
    }

    void OnAnimationFrame(long generation) {
        if (generation != _generation || _callback == null)
            return;

        long nowTimestamp = Stopwatch.GetTimestamp();
        double nowSeconds = (nowTimestamp - _clockOrigin) * SecondsPerTick;
        if (_lastCallbackTimeSeconds is { } last) {
            double callbackDt = nowSeconds - last;
            if (callbackDt is >= 0.0005 and <= 0.1) {
                _compositorFrameSeconds = _compositorFrameSeconds > 0
                    ? _compositorFrameSeconds + (callbackDt - _compositorFrameSeconds) * CompositorIntervalEmaAlpha
                    : callbackDt;
            }
        }
        _lastCallbackTimeSeconds = nowSeconds;

        if (ShouldDeliverAnimationFrame(nowSeconds)) {
            var elapsed = Stopwatch.GetElapsedTime(_lastTickTimestamp, nowTimestamp);
            _lastTickTimestamp = nowTimestamp;
            if (elapsed > TimeSpan.Zero) {
                DeliveredFrames++;
                _tick?.Invoke(elapsed > MaxFrameDelta ? MaxFrameDelta : elapsed);
            }
        }

        if (generation == _generation && _callback != null)
            _topLevel?.RequestAnimationFrame(_callback);
    }

    bool ShouldDeliverAnimationFrame(double nowSeconds) {
        if (_frameRateMode == FrameRateMode.Unlimited)
            return true;

        double effectiveFps = _frameRateMode == FrameRateMode.VSync ? _displayRefreshRateHz : _targetFps;
        double targetIntervalSeconds = 1.0 / effectiveFps;
        if (_frameRateMode == FrameRateMode.VSync
            && _compositorFrameSeconds > 0
            && targetIntervalSeconds <= _compositorFrameSeconds * VSyncMatchTolerance) {
            _nextTickTimeSeconds = null;
            return true;
        }

        if (_nextTickTimeSeconds is not { } deadline) {
            _nextTickTimeSeconds = nowSeconds + targetIntervalSeconds;
            return true;
        }

        double toleranceSeconds = _compositorFrameSeconds > 0
            ? Math.Min(_compositorFrameSeconds * 0.5, targetIntervalSeconds * MaxDeadlineToleranceRatio)
            : targetIntervalSeconds * MaxDeadlineToleranceRatio;
        if (nowSeconds + toleranceSeconds < deadline)
            return false;

        deadline += targetIntervalSeconds;
        _nextTickTimeSeconds = deadline < nowSeconds ? nowSeconds + targetIntervalSeconds : deadline;
        return true;
    }

    public void Dispose() {
        _tick = null;
        Detach();
    }
}
