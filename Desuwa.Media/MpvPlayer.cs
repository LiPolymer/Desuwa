using System.Diagnostics;
using System.Runtime.InteropServices;
using Desuwa.Graphics;

namespace Desuwa.Media;

public readonly record struct VideoSettings(bool Muted, double Volume, double Speed, bool Loop, double Rate,
    int OutputDivisor = 1);
public readonly record struct VideoInfo(int Width, int Height, double Duration, bool Ended, string? Error, string? Decoder);

public sealed class MpvPlayer : IDisposable {
    readonly Lock _gate = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Action<VideoFrame> _publish;
    readonly Action<VideoInfo> _changed;
    readonly bool _preview;
    VideoSettings _settings;
    volatile bool _stopped, _software;
    long _updates, _skipped;

    public Task Completion { get; }
    public long Updates => Interlocked.Read(ref _updates);
    public long Skipped => Interlocked.Read(ref _skipped);

    public MpvPlayer(string path, VideoSettings settings, GpuBridge? bridge,
        Action<VideoFrame> publish, Action<VideoInfo> changed, bool preview = false) {
        _settings = settings;
        _publish = publish;
        _changed = changed;
        _preview = preview;
        Completion = Task.Factory.StartNew(() => Run(path, bridge), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Update(VideoSettings settings) {
        lock (_gate) {
            if (_stopped || _settings == settings)
                return;
            _settings = settings;
            _wake.Set();
        }
    }

    public void UseSoftware() {
        lock (_gate) {
            if (_stopped || _software)
                return;
            _software = true;
            _wake.Set();
        }
    }

    public void Dispose() {
        lock (_gate) {
            if (_stopped)
                return;
            _stopped = true;
            _wake.Set();
        }
    }

    void Run(string path, GpuBridge? bridge) {
        try {
            if (_stopped)
                return;
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("视频壁纸仅支持 Windows 平台。");
            path = Path.GetFullPath(path);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
                throw new FileNotFoundException("找不到本地视频文件。", path);

            double? restart = 0;
            if (bridge != null && !_software && !_preview) {
                try {
                    restart = RunOutput(path, bridge, 0);
                } catch (GpuException) {
                    // No device could be created. No playback position to recover.
                }
            }
            // Terminate the first core (including audio) and release its device before reopening.
            if (!_stopped && restart.HasValue)
                RunOutput(path, null, restart.Value);
        } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
            Fail($"无法加载视频解码器。{MpvContext.Installation}");
        } catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException or ExternalException) {
            Fail(ex.Message);
        } finally {
            lock (_gate) {
                _stopped = true;
                _wake.Dispose();
            }
        }
    }

    void Fail(string message) {
        if (!_stopped)
            _changed(new(0, 0, 0, false, message, null));
    }

    // A position requests a software restart; null means playback is finished.
    double? RunOutput(string path, GpuBridge? bridge, double start) {
        using var pool = bridge == null ? null : new GpuTexturePool(bridge);
        using var mpv = new MpvContext();
        try {
            mpv.Open(path, pool?.Device ?? 0, _wake, _preview, start);
            Play(mpv, new VideoOutput(mpv, pool));
        } catch (GpuException) when (pool != null) {
            UseSoftware();
        }
        if (_stopped || pool == null || !_software)
            return null;
        if (!mpv.Ready)
            return 0;
        _changed(mpv.Info with { Decoder = null });
        return mpv.CapturePosition(_wake);
    }

    void Play(MpvContext mpv, VideoOutput output) {
        bool gpu = output.IsGpu;
        int width = 0, height = 0, divisor = 0;
        VideoInfo announced = default;
        VideoSettings? applied = null;
        bool published = false;
        double due = 0;

        while (!_stopped && !(gpu && _software)) {
            mpv.DrainEvents();
            bool incoming = mpv.NextFrame();
            if (incoming)
                Interlocked.Increment(ref _updates);
            if (!mpv.Ready) {
                // libmpv waits for the first flip before PLAYBACK_RESTART. A skipped
                // flip retains that frame for redraw once its metadata is available.
                if (incoming)
                    mpv.Skip();
                _wake.WaitOne();
                continue;
            }

            VideoSettings settings;
            lock (_gate)
                settings = _settings;
            if (!_preview && (settings != applied || mpv.Info.Ended && settings.Loop)) {
                if (settings.Rate != applied?.Rate)
                    due = 0;
                mpv.Apply(applied, settings);
                applied = settings;
            }
            var info = _preview ? mpv.Info with { Ended = false } : mpv.Info;
            if (info.Width != announced.Width || info.Height != announced.Height || settings.OutputDivisor != divisor) {
                divisor = settings.OutputDivisor;
                double scale = Math.Min(1d / Math.Max(1, divisor), (_preview ? 768d : 4096d) / Math.Max(info.Width, info.Height));
                width = Math.Max(1, (int)Math.Round(info.Width * scale));
                height = Math.Max(1, (int)Math.Round(info.Height * scale));
            }
            if (info != announced) {
                announced = info;
                _changed(info);
            }

            if (incoming || !published) {
                long now = Stopwatch.GetTimestamp();
                bool skip = published && (settings.Rate <= 0 || now < due);
                var frame = skip ? null : output.Render(width, height);
                if (frame == null) {
                    if (incoming) {
                        mpv.Skip();
                        Interlocked.Increment(ref _skipped);
                    }
                } else {
                    if (_stopped || gpu && _software) {
                        frame.Dispose();
                        return;
                    }
                    _publish(frame);
                    if (_preview)
                        return;
                    published = true;
                    if (settings.Rate > 0) {
                        double period = Stopwatch.Frequency / settings.Rate;
                        // Keep the demand grid across small timing variations, without
                        // accumulating a burst of missed deadlines during a stall.
                        due = Math.Max(due + period, now + period / 2);
                    }
                }
            }
            // Only retry a busy first target: a paused player won't get another frame.
            _wake.WaitOne(published ? Timeout.Infinite : 16);
        }
    }
}
