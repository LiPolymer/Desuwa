using Avalonia.Threading;

namespace Desuwa.CorePlugin.Elements.Clock;

public sealed class ClockService : IDisposable {
    readonly TimeProvider _time;
    readonly DispatcherTimer _timer = new();
    Action<DateTimeOffset>? _tick;
    bool _disposed;

    public ClockService(TimeProvider time) {
        _time = time;
        _timer.Tick += OnTick;
    }

    public DateTimeOffset UtcNow => _time.GetUtcNow();

    public event Action<DateTimeOffset> Tick {
        add {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _tick += value;
            if (!_timer.IsEnabled) {
                ScheduleNextSecond(UtcNow);
                _timer.Start();
            }
        }
        remove {
            _tick -= value;
            if (_tick is null)
                _timer.Stop();
        }
    }

    void OnTick(object? sender, EventArgs e) {
        var now = UtcNow;
        ScheduleNextSecond(now);
        _tick?.Invoke(now);
    }

    void ScheduleNextSecond(DateTimeOffset now) => _timer.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond);

    public void Dispose() {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _tick = null;
    }
}
