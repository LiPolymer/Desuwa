using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Sources.Audio;

internal static class AudioDriverSources {
    internal const string EnergyId = "desuwa.core:audio-energy";
    internal const string BassId = "desuwa.core:audio-bass";

    internal static void Register(PluginBuilder builder) {
        builder.DriverSource(
            new DriverSourceDescriptor(
                EnergyId, "音频能量", DriverSourceScope.Surface,
                DriverValueKind.Number,
                PresentationActivity.Animated, LiveOnly: true, Icon: "SoundWaveCircle", PreferInline: true, Category: "信号"),
            static surface => new AudioSourceInstance(
                surface.Root.Services.GetService(typeof(AudioCaptureService)) as AudioCaptureService,
                bassOnly: false));

        builder.DriverSource(
            new DriverSourceDescriptor(
                BassId, "音频低频", DriverSourceScope.Surface,
                DriverValueKind.Number,
                PresentationActivity.Animated, LiveOnly: true, Icon: "SoundWaveCircle", PreferInline: true, Category: "信号"),
            static surface => new AudioSourceInstance(
                surface.Root.Services.GetService(typeof(AudioCaptureService)) as AudioCaptureService,
                bassOnly: true));
    }

    sealed class AudioSourceInstance(AudioCaptureService? service, bool bassOnly) : IDriverRuntime {
        readonly float[] _spectrum = new float[AudioCaptureService.BandCount];
        readonly int _bassBins = Math.Max(1, AudioCaptureService.BandCount / 6);
        Action? _woke;
        bool _subscribed;
        float _cachedValue;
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
                _cachedValue = 0;
                _active = false;
            }
        }

        void OnResumed() => _woke?.Invoke();

        public void PrepareFrame(TimeSpan elapsed, double dtSeconds) {
            if (!_subscribed || service == null) {
                _cachedValue = 0;
                _active = false;
                return;
            }
            service.CopySpectrum(_spectrum, out float energy, out bool isActive);
            _active = isActive;
            if (!bassOnly) {
                _cachedValue = Math.Clamp(energy, 0, 1);
                return;
            }
            float sum = 0;
            for (int i = 0; i < _bassBins; i++)
                sum += _spectrum[i];
            _cachedValue = Math.Clamp(sum / _bassBins, 0, 1);
        }

        public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
            needsMore = _active;
            return DriverValue.FromNumber(_cachedValue);
        }

        public void Dispose() => SetActive(false);
    }
}
