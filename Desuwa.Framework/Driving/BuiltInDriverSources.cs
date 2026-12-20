using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Driving;

internal static class BuiltInDriverSources {
    internal static IReadOnlyList<IDriverSourceFactory> All { get; } = [
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.Wave, "时间波形", DriverSourceScope.Surface,
                DriverSourceParams.Period | DriverSourceParams.Phase,
                DriverValueKind.Number, PresentationActivity.Animated),
            static surface => new WaveSource(surface.Session.DriverPhases)),
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.Spin, "匀速循环", DriverSourceScope.Surface,
                DriverSourceParams.Period,
                DriverValueKind.Number, PresentationActivity.Animated),
            static surface => new SpinSource(surface.Session.DriverPhases)),
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.Hover, "悬停", DriverSourceScope.Host,
                DriverSourceParams.Smoothing,
                DriverValueKind.Number, PresentationActivity.Pointer),
            static _ => new HoverSource()),
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.PointerX, "鼠标 X", DriverSourceScope.Surface,
                DriverSourceParams.Smoothing,
                DriverValueKind.Number, PresentationActivity.Pointer),
            static _ => new PointerSource(axisX: true)),
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.PointerY, "鼠标 Y", DriverSourceScope.Surface,
                DriverSourceParams.Smoothing,
                DriverValueKind.Number, PresentationActivity.Pointer),
            static _ => new PointerSource(axisX: false)),
        new DelegateDriverSourceFactory(
            new DriverSourceDescriptor(
                DriverSources.Variable, "变量", DriverSourceScope.Surface,
                DriverSourceParams.Variable | DriverSourceParams.Smoothing,
                DriverValueKind.Number, PresentationActivity.Static),
            static _ => new VariablePlaceholderSource())
    ];

    sealed class WaveSource(DriverPhaseStore phases) : IDriverSourceInstance {
        public DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore) {
            var phase = phases.For(context.Owner, context.DriverIndex);
            phase.SetRate(1 / Math.Max(DriverMath.MinPeriod, driver.PeriodSeconds));
            needsMore = true;
            return DriverValue.FromNumber(Math.Sin((phase.Cycles + driver.PhaseOffset / 360.0) * Math.Tau));
        }
        public void Dispose() { }
    }

    sealed class SpinSource(DriverPhaseStore phases) : IDriverSourceInstance {
        public DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore) {
            var phase = phases.For(context.Owner, context.DriverIndex);
            phase.SetRate(1 / Math.Max(DriverMath.MinPeriod, driver.PeriodSeconds));
            needsMore = true;
            return DriverValue.FromNumber(phase.Cycles);
        }
        public void Dispose() { }
    }

    sealed class HoverSource : IDriverSourceInstance {
        public DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return DriverValue.FromNumber(context.IsHovered ? 1 : 0);
        }
        public void Dispose() { }
    }

    sealed class PointerSource(bool axisX) : IDriverSourceInstance {
        public DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            double v = context.NormalizedPointer is { } p
                ? ((axisX ? p.X : p.Y) - 0.5) * 2
                : 0;
            return DriverValue.FromNumber(v);
        }
        public void Dispose() { }
    }

    // Variable sampling is resolved directly by DriverEngine's cached DAG.
    sealed class VariablePlaceholderSource : IDriverSourceInstance {
        public DriverValue Sample(ValueDriver driver, in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            return DriverValue.Zero;
        }
        public void Dispose() { }
    }
}
