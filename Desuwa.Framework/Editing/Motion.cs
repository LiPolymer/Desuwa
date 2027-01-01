using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace Desuwa.Framework.Editing;

/// <summary>Durations in milliseconds for editor feedback and transitions.</summary>
public enum MotionDuration { Instant = 80, Fast = 120, Normal = 180, Slow = 260, Emphasis = 360 }
public enum MotionEase { Standard, Enter, Exit, Spring, Linear, WindowEnter, WindowExit, Emphasized }

/// <summary>Editor motion preferences and normalized easing for time-sampled presentations.</summary>
public static class Motion {
    public static bool Enabled { get; private set; } = true;
    internal static event Action? PreferenceChanged;

    internal static void SetEnabled(bool enabled) {
        if (Enabled == enabled) return;
        Enabled = enabled;
        PreferenceChanged?.Invoke();
    }

    /// <summary>Input is clamped to [0, 1]. Only Spring may overshoot.</summary>
    public static double Ease(double t, MotionEase easing = MotionEase.Standard) {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double remaining = 1 - t;
        return easing switch {
            MotionEase.Linear => t,
            MotionEase.Enter => 1 - remaining * remaining * remaining,
            MotionEase.Exit => t * t,
            // Settle with zero end velocity but avoid a long, nearly stationary tail.
            MotionEase.WindowEnter => 1 - remaining * remaining / (1 + 3 * t),
            // Closing should respond on the first frame, even after reversing direction.
            MotionEase.WindowExit => t * (.45 + .55 * t * t),
            // Large changes in geometry accelerate briefly, then brake early.
            MotionEase.Emphasized => t * t / (t * t + .32 * remaining * remaining),
            MotionEase.Spring => 1 + remaining * remaining * (2.4 * t - 1),
            _ => t * t * (3 - 2 * t)
        };
    }
}

/// <summary>
/// Interruptible scalar transition for a control, driven by its window's animation frames.
/// Use on the UI thread. Detaching cancels the transition. No frames are requested while idle.
/// </summary>
public sealed class MotionTrack {
    readonly Control _owner;
    readonly Action<double> _apply;
    readonly Action<TimeSpan> _frame;
    TopLevel? _root;
    Action? _completed;
    MotionEase _ease;
    double _from, _to, _duration;
    long _start;
    bool _queued;

    public MotionTrack(Control owner, Action<double> apply, double initial = 0) {
        _owner = owner;
        _apply = apply;
        _frame = Tick;
        Value = initial;
    }

    public double Value { get; private set; }
    public bool IsRunning => _root != null;

    /// <summary>Retarget from the displayed value, replacing any pending completion. May finish synchronously.</summary>
    public void To(double target, MotionDuration duration = MotionDuration.Normal,
        MotionEase easing = MotionEase.Standard, Action? completed = null) =>
        Start(target, (int)duration, easing, completed);

    // Window tracks are normalized. A reversal near the endpoint should take
    // only a few frames, without snapping on longer reversals.
    internal void ToWindow(double target, int milliseconds, MotionEase easing, Action? completed = null) =>
        Start(target, milliseconds * Math.Sqrt(Math.Abs(target - Value)), easing, completed);

    void Start(double target, double milliseconds, MotionEase easing, Action? completed) {
        if (!Motion.Enabled || target == Value || milliseconds <= 0 || TopLevel.GetTopLevel(_owner) is not { IsVisible: true } root) {
            Snap(target);
            completed?.Invoke();
            return;
        }
        if (_root == null) {
            _root = root;
            _owner.DetachedFromVisualTree += Detached;
            root.PropertyChanged += RootChanged;
            Motion.PreferenceChanged += Finish;
        }
        _from = Value;
        _to = target;
        _duration = milliseconds;
        _start = Stopwatch.GetTimestamp();
        _ease = easing;
        _completed = completed;
        Queue();
    }

    void Queue() {
        if (_queued || _root == null) return;
        _queued = true;
        _root.RequestAnimationFrame(_frame);
    }

    void Tick(TimeSpan _) {
        _queued = false;
        if (_root == null) return;
        double t = Stopwatch.GetElapsedTime(_start).TotalMilliseconds / _duration;
        if (t >= 1 || !_root.IsVisible) {
            Finish();
            return;
        }
        _apply(Value = _from + (_to - _from) * Motion.Ease(t, _ease));
        Queue();
    }

    void Finish() {
        if (_root == null) return;
        var completed = _completed;
        Snap(_to);
        completed?.Invoke();
    }

    void RootChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        // Hidden top levels may stop producing frames before the next tick.
        if (e.Property == Visual.IsVisibleProperty && _root is { IsVisible: false }) {
            _queued = false;
            Finish();
        }
    }

    void Detached(object? sender, VisualTreeAttachmentEventArgs e) {
        Cancel();
        _queued = false;
    }

    /// <summary>Cancel and immediately display the given value.</summary>
    public void Snap(double value) {
        Cancel();
        _apply(Value = value);
    }

    /// <summary>Stop at the last displayed value without invoking the completion.</summary>
    public void Cancel() {
        if (_root == null) return;
        _root.PropertyChanged -= RootChanged;
        _root = null;
        _completed = null;
        _owner.DetachedFromVisualTree -= Detached;
        Motion.PreferenceChanged -= Finish;
    }
}
