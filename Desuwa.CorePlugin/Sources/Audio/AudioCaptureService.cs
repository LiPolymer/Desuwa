using Avalonia.Threading;

namespace Desuwa.CorePlugin.Sources.Audio;

internal sealed class AudioCaptureService : IDisposable {
    public const int BandCount = Radix2Fft.BandCount;

    readonly Lock _gate = new();
    readonly Radix2Fft _fft = new();
    readonly WasapiLoopbackCapture _capture;
    readonly float[] _spectrum = new float[BandCount];
    readonly float[] _scratchBands = new float[BandCount];

    Action? _activityResumed;
    int _subscribers;
    int _seq;
    float _energy;
    bool _isActive;
    bool _disposed;

    public event Action? ActivityResumed {
        add {
            lock (_gate) {
                if (!_disposed && value != null)
                    _activityResumed += value;
            }
        }
        remove {
            lock (_gate) {
                if (value != null)
                    _activityResumed -= value;
            }
        }
    }

    public AudioCaptureService() {
        _capture = new WasapiLoopbackCapture(OnAudioSamples);
    }

    public void Subscribe() {
        bool start = false;
        lock (_gate) {
            if (_disposed)
                return;
            _subscribers++;
            if (_subscribers == 1) {
                _fft.Reset();
                start = true;
            }
        }
        if (start)
            _capture.Start();
    }

    public void Unsubscribe() {
        bool stop = false;
        lock (_gate) {
            if (_subscribers <= 0)
                return;
            _subscribers--;
            if (_subscribers == 0)
                stop = true;
        }
        if (stop) {
            _capture.Stop();
            PublishZero();
        }
    }

    public void CopySpectrum(Span<float> destination, out float energy, out bool isActive) {
        int count = Math.Min(destination.Length, BandCount);
        for (int attempt = 0; attempt < 8; attempt++) {
            int s1 = Volatile.Read(ref _seq);
            if ((s1 & 1) != 0) {
                Thread.SpinWait(4);
                continue;
            }

            _spectrum.AsSpan(0, count).CopyTo(destination);
            energy = _energy;
            isActive = _isActive;

            Thread.MemoryBarrier();
            if (Volatile.Read(ref _seq) == s1)
                return;
        }

        // Fallback if writer was preempted mid-copy; never block the UI thread.
        destination[..count].Clear();
        energy = 0f;
        isActive = _isActive;
    }

    void OnAudioSamples(ReadOnlySpan<float> monoSamples, int sampleRate) {
        _fft.PushAndCompute(monoSamples, sampleRate, _scratchBands, out float energy, out bool isSilent);
        bool active = !isSilent;
        bool becameActive = active && !_isActive;

        Interlocked.Increment(ref _seq);
        Thread.MemoryBarrier();
        _scratchBands.AsSpan(0, BandCount).CopyTo(_spectrum);
        _energy = energy;
        _isActive = active;
        Interlocked.Increment(ref _seq);

        if (becameActive)
            NotifyResumed();
    }

    void PublishZero() {
        Interlocked.Increment(ref _seq);
        Thread.MemoryBarrier();
        Array.Clear(_spectrum);
        _energy = 0f;
        _isActive = false;
        Interlocked.Increment(ref _seq);
    }

    void NotifyResumed() {
        Action? handler;
        lock (_gate) {
            if (_disposed || _subscribers == 0)
                return;
            handler = _activityResumed;
        }
        if (handler != null)
            Dispatcher.UIThread.Post(handler, DispatcherPriority.Render);
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed)
                return;
            _disposed = true;
            _subscribers = 0;
            _activityResumed = null;
        }
        _capture.Dispose();
        PublishZero();
    }
}
