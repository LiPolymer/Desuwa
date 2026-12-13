using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public enum FrameRateMode {
    Fixed,
    VSync,
    Unlimited,
}

public sealed class SceneSurface : Decorator, IDisposable {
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

    readonly Dictionary<Guid, ElementContext> _contexts = [];
    readonly ElementHost _root;
    readonly List<ModifierContext> _observers = [];
    readonly DispatcherTimer _frameTimer;
    readonly long _clockOrigin = Stopwatch.GetTimestamp();
    Action<TimeSpan>? _frameTick;
    Action? _pointerChanged;
    TopLevel? _topLevel;
    Action<TimeSpan>? _animationFrameCallback;
    long _animationLoopGeneration;
    long _lastTickTimestamp;
    double _lastCallbackTimeSeconds;
    double _compositorFrameSeconds;
    double _nextTickTimeSeconds;
    int _targetFps = DefaultTargetFps;
    FrameRateMode _frameRateMode = FrameRateMode.Fixed;
    double _displayRefreshRateHz = DefaultDisplayRefreshRateHz;
    bool _animationFramePending;
    bool _hasTickBaseline;
    bool _hasCallbackTime;
    bool _hasNextTickDeadline;
    bool _isPaused;
    bool _disposed;

    internal SceneSession Session { get; }
    public string? DisplayName { get; }
    public ElementContext Root => _root.Context;
    public IEnumerable<ElementHost> Hosts => _contexts.Values.Select(static context => context.Host);
    public bool IsPaused => _isPaused;
    public Point? PointerPosition { get; private set; }
    public Point? NormalizedPointer { get; private set; }
    public bool NeedsPointerPreview => _observers.Count != 0 || _pointerChanged != null;

    public int TargetFps {
        get => _targetFps;
        set {
            var clamped = Math.Clamp(value, MinTargetFps, MaxTargetFps);
            if (_targetFps == clamped)
                return;
            _targetFps = clamped;
            OnPacingChanged(resetCompositorEstimate: false);
        }
    }

    public FrameRateMode FrameRateMode {
        get => _frameRateMode;
        set {
            if (_frameRateMode == value)
                return;
            _frameRateMode = value;
            OnPacingChanged(resetCompositorEstimate: false);
        }
    }

    public double DisplayRefreshRateHz {
        get => _displayRefreshRateHz;
        set {
            var clamped = double.IsFinite(value)
                ? Math.Clamp(value, MinDisplayRefreshRateHz, MaxDisplayRefreshRateHz)
                : DefaultDisplayRefreshRateHz;
            if (_displayRefreshRateHz == clamped)
                return;
            _displayRefreshRateHz = clamped;
            OnPacingChanged(resetCompositorEstimate: true);
        }
    }

    public event Action? ChildrenChanged;
    public event Action<bool>? PausedChanged;
    public event Action? PointerPreviewRequirementChanged;

    public event Action? PointerChanged {
        add {
            bool had = NeedsPointerPreview;
            _pointerChanged += value;
            if (!had && NeedsPointerPreview)
                PointerPreviewRequirementChanged?.Invoke();
        }
        remove {
            bool had = NeedsPointerPreview;
            _pointerChanged -= value;
            if (had && !NeedsPointerPreview)
                PointerPreviewRequirementChanged?.Invoke();
        }
    }

    public event Action<TimeSpan>? FrameTick {
        add {
            _frameTick += value;
            UpdateFrameLoop();
        }
        remove {
            _frameTick -= value;
            UpdateFrameLoop();
        }
    }

    internal void NotifyChildrenChanged() => ChildrenChanged?.Invoke();

    internal SceneSurface(SceneSession session, string? displayName) {
        Session = session;
        DisplayName = displayName;
        _isPaused = session.Purpose == ScenePurpose.Thumbnail;
        if (session.IsPreview)
            IsHitTestVisible = false;
        ClipToBounds = true;
        _frameTimer = new DispatcherTimer(FallbackTimerInterval(), DispatcherPriority.Render, OnFallbackTimerTick);
        _frameTimer.Stop();
        _root = new ElementHost(this, session.Document.Root, null);
        Child = _root;
    }

    public ElementContext? Find(Guid id) => _contexts.GetValueOrDefault(id);
    public ElementHost? FindHost(Guid id) => _contexts.TryGetValue(id, out var context) ? context.Host : null;

    public void SetPaused(bool paused) {
        if (_disposed || _isPaused == paused)
            return;
        _isPaused = paused;
        UpdateFrameLoop();
        PausedChanged?.Invoke(paused);
    }

    internal void Observe(ModifierContext context) {
        bool had = NeedsPointerPreview;
        _observers.Add(context);
        if (!had && NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    internal void Forget(ModifierContext context) {
        bool had = NeedsPointerPreview;
        _observers.Remove(context);
        if (had && !NeedsPointerPreview)
            PointerPreviewRequirementChanged?.Invoke();
    }

    // Only preview hover and desktop pointer coordinates when Explorer or the editor owns input.
    // Do not synthesize presses or let hover preview tunnel through another component or a clip.
    public void PreviewPointer(Point? point) {
        if (!NeedsPointerPreview)
            return;
        var inside = point is { } p && Bounds.Width > 0 && Bounds.Height > 0 && new Rect(Bounds.Size).Contains(p);
        Point? position = inside ? point : null;
        Point? normalized = inside
            ? new Point(Math.Clamp(point!.Value.X / Bounds.Width, 0, 1), Math.Clamp(point.Value.Y / Bounds.Height, 0, 1))
            : null;

        if (PointerPosition != position || NormalizedPointer != normalized) {
            PointerPosition = position;
            NormalizedPointer = normalized;
            _pointerChanged?.Invoke();
        }

        if (_observers.Count == 0)
            return;
        var hit = position is { } pos ? this.InputHitTest(pos) as Visual : null;
        foreach (var context in _observers)
            context.PreviewPointer(hit != null && (hit == context.Layer || context.Layer.IsVisualAncestorOf(hit)));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (_disposed)
            return;
        SetTopLevel(TopLevel.GetTopLevel(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        SetTopLevel(null);
        base.OnDetachedFromVisualTree(e);
    }

    void SetTopLevel(TopLevel? topLevel) {
        if (ReferenceEquals(_topLevel, topLevel))
            return;
        _topLevel = topLevel;
        _animationLoopGeneration++;
        _animationFramePending = false;
        if (topLevel != null) {
            var generation = _animationLoopGeneration;
            _animationFrameCallback = timestamp => OnAnimationFrame(generation, timestamp);
        } else {
            _animationFrameCallback = null;
        }
        ResetPacingState(resetCompositorEstimate: true);
        UpdateFrameLoop();
    }

    void OnPacingChanged(bool resetCompositorEstimate) {
        _frameTimer.Interval = FallbackTimerInterval();
        ResetPacingState(resetCompositorEstimate);
    }

    void ResetPacingState(bool resetCompositorEstimate) {
        _hasNextTickDeadline = false;
        if (resetCompositorEstimate) {
            _hasCallbackTime = false;
            _compositorFrameSeconds = 0;
        }
    }

    bool ShouldRunFrameLoop => !_disposed && !_isPaused && _frameTick != null;

    void UpdateFrameLoop() {
        if (!ShouldRunFrameLoop) {
            if (_frameTimer.IsEnabled)
                _frameTimer.Stop();
            _hasTickBaseline = false;
            ResetPacingState(resetCompositorEstimate: true);
            return;
        }

        if (!_hasTickBaseline) {
            _lastTickTimestamp = Stopwatch.GetTimestamp();
            _hasTickBaseline = true;
        }

        if (_topLevel != null) {
            if (_frameTimer.IsEnabled)
                _frameTimer.Stop();
            RequestNextAnimationFrame();
        } else if (!_frameTimer.IsEnabled) {
            _frameTimer.Interval = FallbackTimerInterval();
            _frameTimer.Start();
        }
    }

    void RequestNextAnimationFrame() {
        if (_animationFramePending || !ShouldRunFrameLoop || _topLevel == null || _animationFrameCallback == null)
            return;
        _animationFramePending = true;
        _topLevel.RequestAnimationFrame(_animationFrameCallback);
    }

    void OnAnimationFrame(long generation, TimeSpan _) {
        if (generation != _animationLoopGeneration)
            return;
        _animationFramePending = false;

        if (!ShouldRunFrameLoop || _topLevel == null) {
            UpdateFrameLoop();
            return;
        }

        long nowTimestamp = Stopwatch.GetTimestamp();
        double nowSeconds = (nowTimestamp - _clockOrigin) * SecondsPerTick;

        if (_hasCallbackTime) {
            double callbackDt = nowSeconds - _lastCallbackTimeSeconds;
            if (callbackDt is >= 0.0005 and <= 0.1) {
                _compositorFrameSeconds = _compositorFrameSeconds > 0
                    ? _compositorFrameSeconds + (callbackDt - _compositorFrameSeconds) * CompositorIntervalEmaAlpha
                    : callbackDt;
            }
        }
        _lastCallbackTimeSeconds = nowSeconds;
        _hasCallbackTime = true;

        if (ShouldDeliverAnimationFrame(nowSeconds))
            DeliverFrameTick(nowTimestamp);

        if (generation == _animationLoopGeneration && ShouldRunFrameLoop && _topLevel != null)
            RequestNextAnimationFrame();
    }

    bool ShouldDeliverAnimationFrame(double nowSeconds) {
        if (_frameRateMode == FrameRateMode.Unlimited) {
            _hasNextTickDeadline = false;
            return true;
        }

        double effectiveFps = _frameRateMode == FrameRateMode.VSync ? _displayRefreshRateHz : _targetFps;
        double targetIntervalSeconds = 1.0 / effectiveFps;

        if (_frameRateMode == FrameRateMode.VSync
            && _compositorFrameSeconds > 0
            && targetIntervalSeconds <= _compositorFrameSeconds * VSyncMatchTolerance) {
            _hasNextTickDeadline = false;
            return true;
        }

        if (!_hasNextTickDeadline) {
            _nextTickTimeSeconds = nowSeconds + targetIntervalSeconds;
            _hasNextTickDeadline = true;
            return true;
        }

        double toleranceSeconds = _compositorFrameSeconds > 0
            ? Math.Min(_compositorFrameSeconds * 0.5, targetIntervalSeconds * MaxDeadlineToleranceRatio)
            : targetIntervalSeconds * MaxDeadlineToleranceRatio;

        if (nowSeconds + toleranceSeconds < _nextTickTimeSeconds)
            return false;

        _nextTickTimeSeconds += targetIntervalSeconds;
        if (_nextTickTimeSeconds < nowSeconds)
            _nextTickTimeSeconds = nowSeconds + targetIntervalSeconds;

        return true;
    }

    void OnFallbackTimerTick(object? sender, EventArgs e) {
        if (!ShouldRunFrameLoop || _topLevel != null) {
            UpdateFrameLoop();
            return;
        }
        DeliverFrameTick(Stopwatch.GetTimestamp());
    }

    void DeliverFrameTick(long nowTimestamp) {
        if (!_hasTickBaseline) {
            _lastTickTimestamp = nowTimestamp;
            _hasTickBaseline = true;
            return;
        }

        var elapsed = Stopwatch.GetElapsedTime(_lastTickTimestamp, nowTimestamp);
        _lastTickTimestamp = nowTimestamp;
        if (elapsed <= TimeSpan.Zero)
            return;
        if (elapsed > MaxFrameDelta)
            elapsed = MaxFrameDelta;
        _frameTick?.Invoke(elapsed);
    }

    TimeSpan FallbackTimerInterval() => _frameRateMode switch {
        FrameRateMode.Unlimited => TimeSpan.FromMilliseconds(1),
        FrameRateMode.VSync => FrameInterval(_displayRefreshRateHz),
        _ => FrameInterval(_targetFps),
    };

    static TimeSpan FrameInterval(double fps) => TimeSpan.FromMilliseconds(1000.0 / fps);

    internal void Register(ElementContext context) => _contexts.Add(context.Element.Id, context);
    internal void Unregister(ElementContext context) => _contexts.Remove(context.Element.Id);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _animationLoopGeneration++;
        _animationFramePending = false;
        _animationFrameCallback = null;
        _topLevel = null;
        _frameTimer.Stop();
        _hasTickBaseline = false;
        _frameTick = null;
        _pointerChanged = null;
        PausedChanged = null;
        PointerPreviewRequirementChanged = null;
        Session.Release(this);
        _root.Dispose();
        Child = null;
    }
}
