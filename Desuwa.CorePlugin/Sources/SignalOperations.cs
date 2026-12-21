using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverValueKind;
using static Desuwa.Framework.Driving.DriverSourceScope;

namespace Desuwa.CorePlugin.Sources;

internal static class SignalOperations {
    static readonly DriverParameter Period = new("period", "周期 (秒)", FromNumber(4), .1, 600, .5, Drivable: true);
    static readonly DriverParameter Phase = new("phase", "相位 (°)", Zero, 0, 360, 15, Drivable: true);
    static readonly DriverParameter Time = new("time", "平滑 (秒)", FromNumber(.15), 0, 5, .05, Drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.DriverSource(new("desuwa.core:wave", "时间波形", Surface, Number, PresentationActivity.Animated,
            Parameters: [Period, Phase], Icon: "Pulse", Category: "信号", Preview: SignalPreview.Wave), static surface => new Oscillator(surface, true));
        builder.DriverSource(new("desuwa.core:spin", "匀速循环", Surface, Number, PresentationActivity.Animated,
            Parameters: [Period], Icon: "ArrowRotateClockwise", Category: "信号",
            Summary: static d => $"{d.Parameter(Period)} s"), static surface => new Oscillator(surface, false));
        builder.DriverSource(new("desuwa.core:hover", "悬停", Host, Number, PresentationActivity.Pointer,
            Icon: "CursorHover", Category: "信号"), static _ => new Pointer(true));
        builder.DriverSource(new("desuwa.core:pointer", "鼠标位置", Surface, Vector2, PresentationActivity.Pointer,
            Icon: "CursorHover", Category: "信号"), static _ => new Pointer(false));
        builder.DriverSource(new("desuwa.core:smooth", "平滑", Surface, Number, PresentationActivity.OnChange,
            Input: Number, Parameters: [Time], Icon: "DataLine", Category: "处理",
            Preview: SignalPreview.Bipolar), static _ => new Smooth());
        builder.DriverSource(new("desuwa.core:smooth-vector2", "平滑", Surface, Vector2, PresentationActivity.OnChange,
            Input: Vector2, Parameters: [Time], Icon: "DataLine", Category: "处理"), static _ => new Smooth());
    }

    sealed class Oscillator(SceneSurface surface, bool wave) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            double cycles = surface.DriverCycles(context.Owner, context.Operation.Id, 1 / context.Parameter(Period).AsNumber());
            needsMore = true;
            return FromNumber(wave ? Math.Sin((cycles + context.Parameter(Phase).AsNumber() / 360) * Math.Tau) : cycles);
        }
        public void Dispose() { }
    }

    sealed class Pointer(bool hover) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            if (hover)
                return FromNumber(context.IsHovered ? 1 : 0);
            return FromVector(context.NormalizedPointer is { } p ? new(p.X * 2 - 1, p.Y * 2 - 1) : default);
        }
        public void Dispose() { }
    }

    sealed class Smooth : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var seconds = context.Parameter(Time).AsNumber();
            if (seconds <= .001 || context.Previous is not { } previous)
                return context.Input;
            double weight = Math.Exp(-context.DeltaSeconds / seconds);
            if (context.Input.Kind == Vector2) {
                var vector = context.Input.AsVector();
                var smoothed = vector * (1 - weight) + previous.AsVector() * weight;
                var delta = vector - smoothed;
                needsMore = delta.X * delta.X + delta.Y * delta.Y > .0005 * .0005;
                return needsMore ? FromVector(smoothed) : context.Input;
            }
            var target = context.Input.AsNumber();
            var next = target + (previous.AsNumber() - target) * weight;
            needsMore = Math.Abs(target - next) > .0005;
            return needsMore ? FromNumber(next) : context.Input;
        }
        public void Dispose() { }
    }
}
