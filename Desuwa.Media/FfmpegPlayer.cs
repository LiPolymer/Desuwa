using System.Diagnostics;
using System.Runtime.InteropServices;
using Desuwa.Graphics;
using FFmpeg.AutoGen;

namespace Desuwa.Media;

public readonly record struct VideoSettings(bool Muted, double Volume, double Speed, bool Loop, double Rate,
    int OutputDivisor = 1);
public readonly record struct VideoInfo(int Width, int Height, double Duration, bool Ended, string? Error, string? Decoder);

public sealed unsafe class FfmpegPlayer : IDisposable {
    const int LookAheadFrames = 5;
    const double LookAheadSeconds = .125;
    readonly Lock _gate = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Action<VideoFrame> _publish;
    readonly Action<VideoInfo> _changed;
    readonly bool _preview, _disableAlpha;
    VideoSettings _settings;
    volatile bool _stopped, _softwareOutput;
    long _updates, _skipped;

    public Task Completion { get; }
    public long Updates => Interlocked.Read(ref _updates);
    public long Skipped => Interlocked.Read(ref _skipped);

    public FfmpegPlayer(string path, VideoSettings settings, GpuBridge? bridge, Action<VideoFrame> publish,
        Action<VideoInfo> changed, bool preview = false, bool disableAlpha = false) {
        _settings = settings;
        _publish = publish;
        _changed = changed;
        _preview = preview;
        _disableAlpha = disableAlpha;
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
            if (_stopped || _softwareOutput)
                return;
            _softwareOutput = true;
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
        GpuTexturePool? pool = null;
        try {
            if (_stopped)
                return;
            FfmpegRuntime.EnsureLoaded();
            if (bridge != null && !_preview) {
                try {
                    pool = new GpuTexturePool(bridge);
                } catch (GpuException ex) {
                    Trace.TraceWarning("FFmpeg matched D3D11 device unavailable: {0}", ex.Message);
                }
            }

            double position = 0;
            while (!_stopped) {
                try {
                    if (!Play(path, pool, ref position))
                        return;
                    position = 0; // Reopen local files where seeking is unavailable.
                } catch (GpuException ex) when (pool != null) {
                    Trace.TraceWarning("FFmpeg hardware decode recovery at {0:0.000}s: {1}", position, ex.Message);
                    pool.Dispose();
                    pool = null;
                }
            }
        } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
            Fail($"无法加载视频解码器。{FfmpegRuntime.Installation}");
        } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException or ExternalException) {
            Fail(ex.Message);
        } finally {
            pool?.Dispose();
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

    bool Play(string path, GpuTexturePool? pool, ref double position) {
        using var input = new FfmpegInput(path, pool?.Device ?? 0, !_preview && OperatingSystem.IsWindows(), _disableAlpha, () => _stopped);
        using var audio = input.HasAudio ? AudioQueue.TryOpen() : null;
        using var output = new FfmpegOutput(pool);
        var pictures = new Queue<PendingPicture>(LookAheadFrames);
        double start = position > 0 && input.TrySeek(position) ? position : 0;
        var clock = new PlaybackClock(start);
        VideoInfo announced = default;
        VideoSettings? applied = null;
        bool published = false, clockStarted = false, eof = false, ended = false;
        double nextDelivery = 0;

        try {
            while (!_stopped) {
                VideoSettings settings;
                lock (_gate)
                    settings = _settings;
                double speed = Math.Clamp(settings.Speed, .1, 4);
                bool paused = settings.Rate <= 0 && !_preview;
                double volume = Math.Clamp(settings.Volume, 0, 1);
                bool silent = settings.Muted || volume == 0;
                double now = PlaybackClock.Now;
                if (settings != applied) {
                    if (settings.Rate != applied?.Rate)
                        nextDelivery = 0;
                    clock.Change(now, clockStarted && !paused ? speed : 0);
                    audio?.Apply(settings, paused || !clockStarted);
                    applied = settings;
                }

                if (ended) {
                    if (!settings.Loop || paused) {
                        _wake.WaitOne();
                        continue;
                    }
                    if (!input.TrySeek(0))
                        return true;
                    clock.Reset(now, 0, speed);
                    audio?.Clear();
                    position = start = 0;
                    nextDelivery = 0;
                    eof = ended = false;
                    _changed(announced = announced with { Ended = false });
                }

                position = clock.Position(now);
                if (paused && published) {
                    _wake.WaitOne();
                    continue;
                }
                audio?.Pump(position, speed, volume);

                PendingPicture? picture = null;
                while (pictures.TryPeek(out var next) && (!clockStarted || next.Time <= position + .001)) {
                    if (picture != null) {
                        picture.Dispose();
                        Interlocked.Increment(ref _skipped);
                    }
                    picture = pictures.Dequeue();
                }
                if (picture != null) {
                    using (picture) {
                        if (published && now < nextDelivery) {
                            Interlocked.Increment(ref _skipped);
                        } else {
                            var geometry = VideoPicture.Inspect(input, picture.Frame, picture.Mask, _disableAlpha);
                            var info = new VideoInfo(geometry.Width, geometry.Height, input.Duration, false, null, geometry.Decoder);
                            var frame = output.Render(picture.Frame, picture.Mask, geometry, geometry.Size(settings.OutputDivisor, _preview), _softwareOutput);
                            if (frame == null) {
                                Interlocked.Increment(ref _skipped);
                            } else {
                                if (_stopped) {
                                    frame.Dispose();
                                    break;
                                }
                                if (info != announced)
                                    _changed(announced = info);
                                _publish(frame);
                                if (_preview)
                                    return false;
                                published = true;
                                if (!clockStarted) {
                                    clock.Reset(PlaybackClock.Now, Math.Max(start, picture.Time), paused ? 0 : speed);
                                    clockStarted = true;
                                    audio?.Apply(settings, paused);
                                }
                                if (settings.Rate > 0) {
                                    double period = 1d / settings.Rate;
                                    nextDelivery = Math.Max(nextDelivery + period, now + period / 2);
                                }
                            }
                        }
                    }
                }

                if (eof && pictures.Count == 0 && position >= input.VideoEnd && (audio == null || audio.Drained)) {
                    if (!published)
                        throw new InvalidDataException("未能读取视频画面。");
                    _changed(announced = announced with { Ended = true });
                    ended = true;
                    continue;
                }

                bool videoNeedsData = !clockStarted || pictures.Count == 0
                    || pictures.Last().Time < position + LookAheadSeconds * speed;
                // A future video frame does not satisfy the interleaved audio stream.
                if (!eof && pictures.Count < LookAheadFrames && (audio == null || !audio.Full || !clockStarted)
                    && (videoNeedsData || !silent && audio?.NeedsData() == true)) {
                    switch (input.Read()) {
                        case MediaSample.Video:
                            Interlocked.Increment(ref _updates);
                            if (input.Time + .001 >= start)
                                pictures.Enqueue(new PendingPicture(input.Frame, input.Mask, input.Time));
                            else
                                Interlocked.Increment(ref _skipped);
                            break;
                        case MediaSample.Audio when !silent && input.Time + LookAheadSeconds >= start:
                            audio?.Convert(input.Frame, input.Time, speed);
                            break;
                        case MediaSample.End:
                            eof = true;
                            audio?.Finish();
                            if (!published && pictures.Count == 0)
                                throw new InvalidDataException("未能读取视频画面。");
                            break;
                    }
                    continue;
                }

                double wait = pictures.TryPeek(out var pending) ? (pending.Time - position) / speed
                    : eof ? (input.VideoEnd - position) / speed : .01;
                if (audio is { Drained: false })
                    wait = Math.Min(wait, .01);
                _wake.WaitOne((int)Math.Clamp(Math.Ceiling(wait * 1000), 1, 250));
            }
            return false;
        } finally {
            while (pictures.TryDequeue(out var picture))
                picture.Dispose();
        }
    }

    // The wallpaper follows a monotonic clock; late PCM is trimmed, not used
    // as the master clock for long-form audio/video synchronization.
    sealed class PlaybackClock(double start) {
        double _position = start, _at, _speed;

        internal static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        internal double Position(double now) => _position + (now - _at) * _speed;
        internal void Change(double now, double speed) => Reset(now, Position(now), speed);

        internal void Reset(double now, double position, double speed) {
            _at = now;
            _position = position;
            _speed = speed;
        }
    }

    sealed class PendingPicture : IDisposable {
        AVFrame* _retained, _mask;
        internal AVFrame* Frame => _retained;
        internal AVFrame* Mask => _mask;
        internal double Time { get; }

        internal PendingPicture(AVFrame* frame, AVFrame* mask, double time) {
            Time = time;
            _retained = ffmpeg.av_frame_clone(frame);
            _mask = mask == null ? null : ffmpeg.av_frame_clone(mask);
            if (_retained != null && (mask == null || _mask != null))
                return;
            Dispose();
            throw new OutOfMemoryException();
        }

        public void Dispose() {
            fixed (AVFrame** retained = &_retained, mask = &_mask) {
                ffmpeg.av_frame_free(retained);
                ffmpeg.av_frame_free(mask);
            }
        }
    }
}
