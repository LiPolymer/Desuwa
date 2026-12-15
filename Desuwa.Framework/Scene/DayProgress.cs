using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Scene;

// Local time is sampled once per minute, shared by every mirror of a session.
// Scrubbing only replaces the sample. Neither sampling path writes to the document.
public sealed class DayProgress {
    readonly SceneClock _clock;
    readonly TimeProvider _time;
    readonly SceneWakeup _alarm;
    Action? _changed;
    PropertyFrame _live;
    PropertyFrame? _preview;

    internal DayProgress(SceneClock clock, TimeProvider time) {
        _clock = clock;
        _time = time;
        _alarm = clock.CreateWakeup(Tick);
        clock.Resumed += Tick;
    }

    public PropertyFrame Current => _preview ?? (_changed == null ? Minute(_time.GetLocalNow()) : _live);

    // Scrubbing changes the time. Dragging a key keeps the observation time
    // fixed and auditions a candidate curve on this session's mirrors only.
    internal PropertyFrame SampleFrame => Current with { Draft = Draft };
    internal DayDraft? Draft {
        get;
        set {
            field = value;
            _changed?.Invoke();
        }
    }

    public PropertyFrame? Preview {
        get => _preview;
        set {
            if (_preview == value)
                return;
            _preview = value;
            if (value != null)
                _alarm.Cancel();
            else
                Sample();
            _changed?.Invoke();
        }
    }

    public event Action Changed {
        add {
            bool first = _changed == null;
            _changed += value;
            if (first && _preview == null)
                Sample();
        }
        remove {
            _changed -= value;
            if (_changed == null)
                _alarm.Cancel();
        }
    }

    static PropertyFrame Minute(DateTimeOffset now) => new(now.Hour * 60 + now.Minute);

    void Sample() {
        var now = _time.GetLocalNow();
        _live = Minute(now);
        if (_clock.IsRunning && _changed != null)
            _alarm.Schedule(TimeSpan.FromTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute));
    }

    void Tick() {
        if (_changed == null || _preview != null)
            return;
        var previous = _live;
        Sample();
        if (previous != _live)
            _changed?.Invoke();
    }
}
