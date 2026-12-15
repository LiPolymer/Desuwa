using System.Diagnostics;

namespace Desuwa.Framework.Scene;

/// <summary>UI-thread scene time. Stops when the last presenting surface stops.</summary>
public sealed class SceneClock {
    readonly Stopwatch _time = new();
    readonly PriorityQueue<SceneWakeup, long> _deadlines = new();
    readonly Action _changed;
    bool _disposed;

    internal SceneClock(Action changed) => _changed = changed;
    internal TimeSpan NextDeadline => _deadlines.TryPeek(out _, out long due)
        ? TimeSpan.FromTicks(due) : TimeSpan.MaxValue;
    public TimeSpan Elapsed => _time.Elapsed;
    internal event Action? Resumed;
    public bool IsRunning => _time.IsRunning;

    /// <summary>Create a reusable one-shot alarm. Dispose it when its owner unmounts.</summary>
    public SceneWakeup CreateWakeup(Action callback) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);
        return new SceneWakeup(this, callback);
    }

    internal void SetRunning(bool running) {
        if (_disposed || running == IsRunning)
            return;
        if (running) {
            _time.Start();
            Resumed?.Invoke();
        } else {
            _time.Stop();
        }
    }

    internal void Schedule(SceneWakeup wakeup, TimeSpan delay) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var deadline = checked(Elapsed.Ticks + Math.Max(1, delay.Ticks));
        if (wakeup.Pending)
            _deadlines.Remove(wakeup, out _, out _);
        _deadlines.Enqueue(wakeup, deadline);
        wakeup.Pending = true;
        _changed();
    }

    internal void Cancel(SceneWakeup wakeup) {
        if (!wakeup.Pending)
            return;
        wakeup.Pending = false;
        _deadlines.Remove(wakeup, out _, out _);
        _changed();
    }

    internal void DispatchDue() {
        // Freeze the cutoff so a callback scheduling itself for zero cannot spin.
        var now = Elapsed.Ticks;
        while (IsRunning && _deadlines.TryPeek(out var wakeup, out var due) && due <= now) {
            _deadlines.Dequeue();
            wakeup.Pending = false;
            wakeup.Invoke();
        }
    }

    internal void Close() {
        _disposed = true;
        _time.Stop();
        while (_deadlines.TryDequeue(out var wakeup, out _))
            wakeup.Pending = false;
    }
}

public sealed class SceneWakeup : IDisposable {
    readonly SceneClock _clock;
    Action? _callback;
    internal bool Pending { get; set; }

    internal SceneWakeup(SceneClock clock, Action callback) {
        _clock = clock;
        _callback = callback;
    }

    /// <summary>Replace the previous deadline. Even a zero delay fires on a later turn.</summary>
    public void Schedule(TimeSpan delay) {
        ObjectDisposedException.ThrowIf(_callback == null, this);
        _clock.Schedule(this, delay);
    }

    public void Cancel() => _clock.Cancel(this);
    internal void Invoke() => _callback?.Invoke();
    public void Dispose() {
        Cancel();
        _callback = null;
    }
}
