using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Sources.Audio;

public sealed partial class AudioDriver : Driver {
    [ObservableProperty] public partial double Bass { get; set; }
    [ObservableProperty] public partial double Threshold { get; set; }
    [ObservableProperty] public partial double Gain { get; set; } = 1;
}

internal static class AudioDriverSources {
    static readonly DriverParameter Bass = new("bass", "低频占比 (%)", DriverValue.Zero, 0, 1, .01,
        DisplayScale: 100, Drivable: true);
    static readonly DriverParameter Threshold = new("threshold", "触发阈值 (%)", DriverValue.Zero, 0, 1, .01,
        DisplayScale: 100, Drivable: true);
    static readonly DriverParameter Gain = new("gain", "增益 (倍)", DriverValue.FromNumber(1), 0, 20, .1, Drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.Driver<AudioDriver>("audio")
            .Catalog("音频", "信号", "SoundWaveCircle")
            .Output(DriverValueKind.Number)
            .Activity(PresentationActivity.Animated, liveOnly: true)
            .Field(Bass, static d => DriverValue.FromNumber(d.Bass), static (d, v) => d.Bass = v.AsNumber())
            .Field(Threshold, static d => DriverValue.FromNumber(d.Threshold), static (d, v) => d.Threshold = v.AsNumber())
            .Field(Gain, static d => DriverValue.FromNumber(d.Gain), static (d, v) => d.Gain = v.AsNumber())
            .Preview(SignalPreview.Envelope)
            .Runtime(static (_, surface) => new AudioSourceInstance(
                surface.Root.Services.GetService(typeof(AudioCaptureService)) as AudioCaptureService));
    }

    sealed class AudioSourceInstance(AudioCaptureService? service) : IDriverRuntime {
        readonly float[] _spectrum = new float[AudioCaptureService.BandCount];
        readonly int _bassBins = Math.Max(1, AudioCaptureService.BandCount / 6);
        Action? _woke;
        bool _subscribed;
        float _energy, _bass;
        bool _active;

        public event Action? Woke {
            add => _woke += value;
            remove => _woke -= value;
        }

        public void SetActive(bool active) {
            if (service == null || _subscribed == active)
                return;
            _subscribed = active;
            if (active) {
                service.ActivityResumed += OnResumed;
                service.Subscribe();
            } else {
                service.ActivityResumed -= OnResumed;
                service.Unsubscribe();
                _energy = _bass = 0;
                _active = false;
            }
        }

        void OnResumed() => _woke?.Invoke();

        public void PrepareFrame(TimeSpan elapsed, double dtSeconds) {
            if (!_subscribed || service == null) {
                _energy = _bass = 0;
                _active = false;
                return;
            }
            service.CopySpectrum(_spectrum, out float energy, out bool isActive);
            _active = isActive;
            _energy = Math.Clamp(energy, 0, 1);
            float sum = 0;
            for (int i = 0; i < _bassBins; i++)
                sum += _spectrum[i];
            _bass = Math.Clamp(sum / _bassBins, 0, 1);
        }

        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = _active;
            var mix = context.Parameter(Bass).AsNumber();
            var threshold = context.Parameter(Threshold).AsNumber();
            var gain = context.Parameter(Gain).AsNumber();
            var level = double.Lerp(_energy, _bass, mix);
            var response = level <= threshold ? 0 : (level - threshold) / (1 - threshold);
            return DriverValue.FromNumber(Math.Min(response * gain, 1));
        }

        public void Dispose() => SetActive(false);
    }
}
