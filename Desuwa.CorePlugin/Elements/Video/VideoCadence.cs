namespace Desuwa.CorePlugin.Elements.Video;

// All deadlines use scene time. PTS and the engine position use media time (100 ns).
internal sealed class VideoCadence {
    static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(500);
    static readonly TimeSpan MaxPrediction = TimeSpan.FromMilliseconds(100);
    TimeSpan _period, _due, _advance, _probeAt;
    TimeSpan? _predicted;
    long? _lastPts;
    long _interval;
    int _consistent;

    internal TimeSpan Reset(TimeSpan now, double rate) {
        _period = TimeSpan.FromSeconds(1 / rate);
        // A composition pulse slightly before the demand grid is preferable to
        // waiting a whole extra refresh. This never advances a media prediction.
        _advance = TimeSpan.FromMilliseconds(Math.Min(2, _period.TotalMilliseconds / 4));
        _due = now + _period;
        _probeAt = now + ProbeInterval;
        _predicted = null;
        _lastPts = null;
        _interval = _consistent = 0;
        return _period - _advance;
    }

    // Read the native playhead only when stable PTS spacing can save a query.
    internal bool Observe(long pts, double speed) {
        var interval = pts - _lastPts.GetValueOrDefault(pts);
        _lastPts = pts;
        if (interval <= 0 || interval > TimeSpan.TicksPerSecond / 4) {
            _consistent = 0;
            _interval = 0;
            return false;
        }
        _consistent = Math.Abs(interval - _interval) <= TimeSpan.TicksPerMillisecond ? _consistent + 1 : 0;
        _interval = interval;
        return _consistent >= 2 && interval > (_period + _advance).Ticks * speed;
    }

    internal TimeSpan Next(TimeSpan now, bool updated, double speed, double? position) {
        // Keep the original deadline on an empty exploratory query. A successful
        // early query instead supplies fresh evidence of the actual PTS spacing.
        if (!updated && _predicted is { } expected && expected > now) {
            _predicted = null;
            _due = expected;
            return expected - now;
        }
        _predicted = null;
        _due += _period;
        if (_due <= now)
            _due = now + _period;
        if (position.HasValue) {
            var remaining = (TimeSpan.FromTicks(_lastPts!.Value + _interval).TotalSeconds - position.Value) / speed;
            if (remaining > 0 && remaining <= _interval / (TimeSpan.TicksPerSecond * speed)) {
                var prediction = now + TimeSpan.FromSeconds(Math.Min(remaining, MaxPrediction.TotalSeconds));
                if (prediction > _due) {
                    // Observed spacing may be an integer multiple of the source period.
                    // Periodically sample at consumer demand, independent of that estimate.
                    if (now >= _probeAt) {
                        _probeAt = now + ProbeInterval;
                        _predicted = prediction;
                        // Probe inside the gap, not just before its first possible
                        // frame. A phase-locked early sample could miss it every time.
                        _due += (prediction - _due) / 2;
                    } else {
                        _due = prediction;
                    }
                    return _due - now;
                }
            }
        }
        return _due - now - _advance;
    }
}
