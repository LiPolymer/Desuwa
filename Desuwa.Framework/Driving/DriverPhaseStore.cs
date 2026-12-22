using System.Runtime.CompilerServices;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

/// <summary>
/// Session-scoped phase integration store anchored to SceneClock so continuous
/// Wave/Spin drivers stay phase-locked across multiple displays.
/// </summary>
internal sealed class DriverPhaseStore(SceneClock clock) {
    readonly ConditionalWeakTable<object, Dictionary<Guid, Phase>> _phases = new();

    internal double For(object owner, Guid id, double cyclesPerSecond) {
        var map = _phases.GetOrCreateValue(owner);
        if (!map.TryGetValue(id, out var phase)) {
            phase = new Phase(clock);
            map.Add(id, phase);
        }
        phase.SetRate(cyclesPerSecond);
        return phase.Cycles;
    }

    internal void Prune(IDrivable owner) {
        if (!_phases.TryGetValue(owner, out var map))
            return;
        var remaining = DriverTree.Walk(owner.Drivers).Select(d => d.Id).ToHashSet();
        foreach (var id in map.Keys)
            if (!remaining.Contains(id))
                map.Remove(id);
    }

    sealed class Phase(SceneClock clock) {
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
