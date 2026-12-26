using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Sources.Audio;

public sealed partial class AudioDriver : Driver {
    [ObservableProperty] public partial double Bass { get; set; }
    [ObservableProperty] public partial double Threshold { get; set; }
    [ObservableProperty] public partial double Gain { get; set; } = 1;
}

internal static class AudioDriverSources {
    static readonly ModelField<double> Bass = new("bass", "低频占比 (%)", Properties.Ratio, 0, drivable: true);
    static readonly ModelField<double> Threshold = new("threshold", "触发阈值 (%)", Properties.Ratio, 0, drivable: true);
    static readonly ModelField<double> Gain = new("gain", "增益 (倍)",
        Properties.Number.WithRange(0, 20).WithStep(.1), 1, drivable: true);

    internal static void Register(PluginBuilder builder) {
        builder.Driver<AudioDriver>("audio")
            .Catalog("音频", "信号", static () => new FluentIcon { Icon = FluentGlyph.SoundWaveCircle, FontSize = 14 })
            .Output(DriverValueKind.Number)
            .Activity(PresentationActivity.Animated, liveOnly: true)
            .Field(Bass, static d => d.Bass, static (d, v) => d.Bass = v)
            .Field(Threshold, static d => d.Threshold, static (d, v) => d.Threshold = v)
            .Field(Gain, static d => d.Gain, static (d, v) => d.Gain = v)
            .Preview(SignalPreview.Envelope)
            .Runtime(static (_, context) => new AudioSourceInstance(
                context.Services.Get<AudioCaptureService>()));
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
            var mix = context.Parameter(Bass);
            var threshold = context.Parameter(Threshold);
            var gain = context.Parameter(Gain);
            var level = double.Lerp(_energy, _bass, mix);
            var response = level <= threshold ? 0 : (level - threshold) / (1 - threshold);
            return DriverValue.FromNumber(Math.Min(response * gain, 1));
        }

        public void Dispose() => SetActive(false);
    }
}
