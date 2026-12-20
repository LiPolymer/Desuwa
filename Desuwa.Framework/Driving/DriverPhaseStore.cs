using System.Runtime.CompilerServices;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

/// <summary>
/// Session-scoped phase integration store anchored to SceneClock so continuous
/// Wave/Spin drivers stay phase-locked across multiple displays.
/// </summary>
internal sealed class DriverPhaseStore(SceneClock clock) {
    readonly ConditionalWeakTable<object, Dictionary<int, Phase>> _phases = new();

    internal Phase For(object owner, int index) {
        var map = _phases.GetOrCreateValue(owner);
        if (!map.TryGetValue(index, out var phase)) {
            phase = new Phase(clock);
            map.Add(index, phase);
        }
        return phase;
    }

    internal sealed class Phase(SceneClock clock) {
        double _cycles, _rate;
        TimeSpan _anchor;
        bool _started;

        internal void SetRate(double cyclesPerSecond) {
            if (_started && _rate == cyclesPerSecond)
                return;
            var now = clock.Elapsed;
            if (_started)
                _cycles += (now - _anchor).TotalSeconds * _rate;
            _anchor = now;
            _rate = cyclesPerSecond;
            _started = true;
        }

        internal double Cycles => _started ? _cycles + (clock.Elapsed - _anchor).TotalSeconds * _rate : 0;
    }
}
