using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;
using static Desuwa.Framework.Driving.DriverValue;
using static Desuwa.Framework.Driving.DriverValueKind;
using static Desuwa.Framework.Driving.DriverSourceScope;

namespace Desuwa.CorePlugin.Sources;

public abstract partial class OscillatorDriver : Driver {
    [ObservableProperty] public partial double Period { get; set; } = 4;
}

public sealed partial class WaveDriver : OscillatorDriver {
    [ObservableProperty] public partial double Phase { get; set; }
}

public sealed class SpinDriver : OscillatorDriver { }
public sealed class HoverDriver : Driver { }
public sealed class PointerDriver : Driver { }

public sealed partial class SmoothDriver<T> : Driver {
    [ObservableProperty] public partial double Time { get; set; } = .15;
}

internal static class SignalOperations {
    static readonly ModelField<double> Period = new("period", "周期 (秒)",
        Properties.Number.WithRange(.1, 600).WithStep(.5), 4, drivable: true);
    static readonly ModelField<double> Phase = new("phase", "相位 (°)",
        Properties.Number.WithRange(0, 360).WithStep(15), 0, drivable: true);
    static readonly ModelField<double> Time = new("time", "平滑 (秒)",
        Properties.Number.WithRange(0, 5).WithStep(.05), .15, drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.Driver<WaveDriver>("wave")
            .Catalog("时间波形", "信号", static () => new FluentIcon { Icon = FluentGlyph.Pulse, FontSize = 14 }).Output(Number).Activity(PresentationActivity.Animated)
            .Field(Period, static d => d.Period, static (d, v) => d.Period = v)
            .Field(Phase, static d => d.Phase, static (d, v) => d.Phase = v)
            .Preview(SignalPreview.Wave)
            .Runtime(static (_, _) => new Oscillator(true));
        builder.Driver<SpinDriver>("spin")
            .Catalog("匀速循环", "信号", static () => new FluentIcon { Icon = FluentGlyph.ArrowRotateClockwise, FontSize = 14 }).Output(Number).Activity(PresentationActivity.Animated)
            .Field(Period, static d => d.Period, static (d, v) => d.Period = v)
            .Summary(static d => $"{FromNumber(d.Period)} s")
            .Runtime(static (_, _) => new Oscillator(false));
        builder.Driver<HoverDriver>("hover")
            .Catalog("悬停", "信号", static () => new FluentIcon { Icon = FluentGlyph.CursorHover, FontSize = 14 }).Scope(Host).Output(Number).Activity(PresentationActivity.Pointer)
            .Runtime(static (_, _) => new Pointer(true));
        builder.Driver<PointerDriver>("pointer")
            .Catalog("鼠标位置", "信号", static () => new FluentIcon { Icon = FluentGlyph.CursorHover, FontSize = 14 }).Scope(Surface).Output(Vector2).Activity(PresentationActivity.Pointer)
            .Runtime(static (_, _) => new Pointer(false));
        RegisterSmooth<double>(builder, "smooth", Number).Preview(SignalPreview.Bipolar);
        RegisterSmooth<Avalonia.Vector>(builder, "smooth-vector2", Vector2);
    }

    static DriverBuilder<SmoothDriver<T>> RegisterSmooth<T>(PluginBuilder builder, string id, DriverValueKind kind) =>
        builder.Driver<SmoothDriver<T>>(id)
            .Catalog("平滑", "处理", static () => new FluentIcon { Icon = FluentGlyph.DataLine, FontSize = 14 }).Input(kind).Output(kind).Activity(PresentationActivity.OnChange)
            .Field(Time, static d => d.Time, static (d, v) => d.Time = v)
            .Runtime(static (_, _) => new Smooth());

    sealed class Oscillator(bool wave) : IDriverRuntime {
        double _cycles, _rate;

        public void SetActive(bool active) {
            if (!active) _rate = 0;
        }

        // Advance once per surface frame at the previous sample's rate, even if sampled repeatedly.
        public void PrepareFrame(TimeSpan elapsed, double dtSeconds) => _cycles += dtSeconds * _rate;

        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            _rate = 1 / context.Parameter(Period);
            needsMore = true;
            return FromNumber(wave ? Math.Sin((_cycles + context.Parameter(Phase) / 360) * Math.Tau) : _cycles);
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
            var seconds = context.Parameter(Time);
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
