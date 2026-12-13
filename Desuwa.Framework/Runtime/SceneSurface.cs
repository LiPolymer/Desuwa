using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public sealed class SceneSurface : Decorator, IDisposable {
    const int DefaultTargetFps = 60;
    static readonly TimeSpan MaxFrameDelta = TimeSpan.FromMilliseconds(100);

    readonly Dictionary<Guid, ElementContext> _contexts = [];
    readonly ElementHost _root;
    readonly List<ModifierContext> _observers = [];
    readonly DispatcherTimer _frameTimer;
    readonly Stopwatch _frameClock = new();
    Action<TimeSpan>? _frameTick;
    Action? _pointerChanged;
    int _targetFps = DefaultTargetFps;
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
            var clamped = Math.Clamp(value, 5, 120);
            if (_targetFps == clamped)
                return;
            _targetFps = clamped;
            _frameTimer.Interval = FrameInterval(clamped);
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
            UpdateFrameTimer();
        }
        remove {
            _frameTick -= value;
            UpdateFrameTimer();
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
        _frameTimer = new DispatcherTimer(FrameInterval(_targetFps), DispatcherPriority.Render, OnFrameTick);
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
        UpdateFrameTimer();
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

    void UpdateFrameTimer() {
        bool shouldRun = !_disposed && !_isPaused && _frameTick != null;
        if (shouldRun) {
            if (!_frameTimer.IsEnabled) {
                _frameClock.Restart();
                _frameTimer.Start();
            }
        } else if (_frameTimer.IsEnabled) {
            _frameTimer.Stop();
            _frameClock.Stop();
        }
    }

    void OnFrameTick(object? sender, EventArgs e) {
        if (_disposed || _isPaused || _frameTick == null) {
            UpdateFrameTimer();
            return;
        }
        var elapsed = _frameClock.Elapsed;
        _frameClock.Restart();
        if (elapsed <= TimeSpan.Zero)
            return;
        if (elapsed > MaxFrameDelta)
            elapsed = MaxFrameDelta;
        _frameTick?.Invoke(elapsed);
    }

    static TimeSpan FrameInterval(int fps) => TimeSpan.FromMilliseconds(1000.0 / fps);

    internal void Register(ElementContext context) => _contexts.Add(context.Element.Id, context);
    internal void Unregister(ElementContext context) => _contexts.Remove(context.Element.Id);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _frameTimer.Stop();
        _frameClock.Stop();
        _frameTick = null;
        _pointerChanged = null;
        PausedChanged = null;
        PointerPreviewRequirementChanged = null;
        Session.Release(this);
        _root.Dispose();
        Child = null;
    }
}
