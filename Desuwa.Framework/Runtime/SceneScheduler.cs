using Avalonia.Controls;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

// All TopLevels on the UI thread enqueue into the same Avalonia MediaContext.
// A session needs one callback, regardless of which displays currently contribute.
internal sealed class SceneScheduler {
    // A coarse wake must leave both a timer quantum and a composition opportunity.
    // Don't arm a timer if the sleep itself would be shorter than that quantum.
    static readonly TimeSpan TimerQuantum = TimeSpan.FromMilliseconds(16);
    readonly HashSet<SceneSurface> _surfaces;
    readonly List<FramePacer> _ready = [];
    readonly Action<TimeSpan> _pulse;
    SceneTimer? _timer;
    TimeSpan? _armed;
    bool _pending, _dispatching;
    TimeSpan? _lastPulse;
    TimeSpan _compositorInterval;

    internal SceneClock Clock { get; }

    internal SceneScheduler(HashSet<SceneSurface> surfaces) {
        _surfaces = surfaces;
        _pulse = Pulse;
        Clock = new SceneClock(Reschedule);
    }

    internal void UpdateVisibility() {
        foreach (var surface in _surfaces) {
            if (surface.IsPresenting) {
                Clock.SetRunning(true);
                Reschedule();
                return;
            }
        }
        Clock.SetRunning(false);
        StopTimer();
        ResetSampling();
    }

    internal void Reschedule() {
        if (_dispatching || _pending || !Clock.IsRunning)
            return;

        var next = Clock.NextDeadline;
        double fastest = 0;
        TopLevel? source = null;
        foreach (var surface in _surfaces) {
            if (!surface.IsPresenting)
                continue;
            var pacer = surface.Pacer;
            source ??= pacer.TopLevel;
            fastest = Math.Max(fastest, surface.DisplayRefreshRateHz);
            var due = pacer.NextFrame;
            if (due < next)
                next = due;
        }
        if (next == TimeSpan.MaxValue) {
            StopTimer();
            ResetSampling();
            return;
        }

        // Avalonia can throttle RAFs that produced no drawing to a DispatcherTimer.
        // Ask for a pulse when work is due instead of repeatedly requesting empty frames.
        var now = Clock.Elapsed;
        if (next > now) {
            _timer ??= SceneTimer.Create(OnTimer);
            var wake = _timer.IsPrecise ? next : next - TimeSpan.FromSeconds(1 / fastest) - TimerQuantum;
            var minimumSleep = _timer.IsPrecise ? TimeSpan.Zero : TimerQuantum;
            if (wake - now > minimumSleep) {
                ResetSampling();
                if (_armed == wake)
                    return;
                _armed = wake;
                _timer.Arm(wake - now);
                return;
            }
        }

        StopTimer();
        _pending = true;
        source!.RequestAnimationFrame(_pulse);
    }

    void StopTimer() {
        if (_armed == null)
            return;
        _timer!.Stop();
        _armed = null;
    }

    void OnTimer() {
        // A posted notification may outlive cancellation or replacement. Re-evaluate
        // the live deadlines; never dispatch the callback captured by an old alarm.
        if (_armed == null)
            return;
        _armed = null;
        // A clock alarm need not wait for a compositor batch (and an empty
        // video query need not cause one). Only published work requests a RAF.
        if (Clock.NextDeadline <= Clock.Elapsed) {
            _dispatching = true;
            try {
                Clock.DispatchDue();
            } finally {
                _dispatching = false;
            }
        }
        Reschedule();
    }

    void ResetSampling() {
        _lastPulse = null;
        _compositorInterval = TimeSpan.Zero;
    }

    void Pulse(TimeSpan timestamp) {
        _pending = false;
        if (!Clock.IsRunning)
            return;
        _dispatching = true;
        try {
            // Only uninterrupted RAF requests sample the compositor. Idle gaps and
            // time asleep say nothing about its refresh rate.
            if (_lastPulse is { } last) {
                var interval = timestamp - last;
                if (interval.TotalMilliseconds is >= 0.5 and <= 100)
                    _compositorInterval = _compositorInterval == TimeSpan.Zero
                        ? interval : _compositorInterval + (interval - _compositorInterval) * 0.15;
            }
            _lastPulse = timestamp;

            // Producers publish first. Include their requests in this same frame.
            // Callbacks may unmount a peer, so don't traverse the live set while invoking them.
            Clock.DispatchDue();
            var now = Clock.Elapsed;
            foreach (var surface in _surfaces) {
                if (surface.Pacer.NextFrame != TimeSpan.MaxValue)
                    _ready.Add(surface.Pacer);
            }
            foreach (var pacer in _ready)
                pacer.Deliver(now, _compositorInterval);
        } finally {
            _ready.Clear();
            _dispatching = false;
            Reschedule();
        }
    }

    internal void Close() {
        StopTimer();
        _timer?.Dispose();
        Clock.Close();
    }
}
