using System.Runtime.CompilerServices;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Modifiers.Motion;

// A late mirror must join the same phase even after a speed edit. Keep the
// integration anchor in session time, not on the serialized modifier or a view.
internal sealed class MotionPhases {
    readonly ConditionalWeakTable<Modifier, Phase> _phases = new();

    internal static Phase For(Modifier model, ModifierContext context) {
        var service = (MotionPhases)context.Element.Services.GetService(typeof(MotionPhases))!;
        return service._phases.GetOrAdd(model, static (_, clock) => new Phase(clock), context.Element.Clock);
    }

    internal sealed class Phase(SceneClock clock) {
        double _cycles, _rate;
        TimeSpan _anchor;

        public double Cycles => (_cycles + (clock.Elapsed - _anchor).TotalSeconds * _rate) % 1;

        internal void SetRate(double cyclesPerSecond) {
            if (_rate == cyclesPerSecond)
                return;
            _cycles = cyclesPerSecond == 0 ? 0 : Cycles;
            _anchor = clock.Elapsed;
            _rate = cyclesPerSecond;
        }
    }
}
