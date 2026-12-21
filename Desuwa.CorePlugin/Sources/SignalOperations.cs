using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverValueKind;
using static Desuwa.Framework.Driving.DriverSourceScope;

namespace Desuwa.CorePlugin.Sources;

internal static class SignalOperations {
    static readonly DriverParameter Period = new("period", "周期 (秒)", FromNumber(4), .1, 600, .5);
    static readonly DriverParameter Phase = new("phase", "相位 (°)", Zero, 0, 360, 15);
    static readonly DriverParameter Time = new("time", "平滑 (秒)", FromNumber(.15), 0, 5, .05);

    internal static void Register(PluginBuilder builder) {
        builder.DriverSource(new("desuwa.core:wave", "时间波形", Surface, Number, PresentationActivity.Animated,
            Parameters: [Period, Phase], Icon: "Pulse", PreferInline: true, Category: "信号"), static surface => new Oscillator(surface, true));
        builder.DriverSource(new("desuwa.core:spin", "匀速循环", Surface, Number, PresentationActivity.Animated,
            Parameters: [Period], Icon: "ArrowRotateClockwise", PreferInline: true, Category: "信号"), static surface => new Oscillator(surface, false));
        builder.DriverSource(new("desuwa.core:hover", "悬停", Host, Number, PresentationActivity.Pointer,
            Icon: "CursorHover", ActiveValueLabel: "悬停目标", PreferInline: true, Category: "信号"), static _ => new Pointer(null));
        builder.DriverSource(new("desuwa.core:pointer-x", "鼠标 X", Surface, Number, PresentationActivity.Pointer,
            Icon: "ArrowsBidirectional", PreferInline: true, Category: "信号"), static _ => new Pointer(true));
        builder.DriverSource(new("desuwa.core:pointer-y", "鼠标 Y", Surface, Number, PresentationActivity.Pointer,
            Icon: "ArrowAutofitHeight", PreferInline: true, Category: "信号"), static _ => new Pointer(false));
        builder.DriverSource(new("desuwa.core:smooth", "平滑", Surface, Number, PresentationActivity.OnChange,
            InputKind: Number, Parameters: [Time], Icon: "DataLine", Category: "处理"), static _ => new Smooth());
    }

    sealed class Oscillator(SceneSurface surface, bool wave) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            var d = context.Operation;
            double cycles = surface.DriverCycles(context.Owner, d.Id, 1 / d.Parameter(Period).AsNumber());
            needsMore = true;
            return FromNumber(wave ? Math.Sin((cycles + d.Parameter(Phase).AsNumber() / 360) * Math.Tau) : cycles);
        }
        public void Dispose() { }
    }

    sealed class Pointer(bool? horizontal) : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            if (horizontal == null)
                return FromNumber(context.IsHovered ? 1 : 0);
            return context.NormalizedPointer is { } p ? FromNumber((horizontal.Value ? p.X : p.Y) * 2 - 1) : Zero;
        }
        public void Dispose() { }
    }

    sealed class Smooth : IDriverRuntime {
        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = false;
            var seconds = context.Operation.Parameter(Time).AsNumber();
            if (seconds <= .001 || context.Previous is not { } previous)
                return context.Input;
            var target = context.Input.AsNumber();
            var next = target + (previous.AsNumber() - target) * Math.Exp(-context.DeltaSeconds / seconds);
            needsMore = Math.Abs(target - next) > .0005;
            return needsMore ? FromNumber(next) : context.Input;
        }
        public void Dispose() { }
    }
}
