using Avalonia.Media;
using Desuwa.Framework.Assets;
using Avalonia.Threading;
using SkiaSharp;

namespace Desuwa.CorePlugin.Sources.MediaSession;

internal enum MediaPlaybackState {
    Idle,
    Playing,
    Paused,
    Stopped
}

internal sealed record MediaSessionSnapshot(
    MediaPlaybackState State,
    string Title,
    string Artist,
    string Album,
    string SourceAppId,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionTimestamp,
    byte[]? CoverBytes,
    Color? CoverAccent,
    int CoverRevision) {

    internal static readonly MediaSessionSnapshot Empty = new(
        MediaPlaybackState.Idle,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        TimeSpan.Zero,
        TimeSpan.Zero,
        DateTimeOffset.UtcNow,
        null,
        null,
        0);

    internal bool HasActiveMedia =>
        State is MediaPlaybackState.Playing or MediaPlaybackState.Paused ||
        (State == MediaPlaybackState.Stopped && !string.IsNullOrWhiteSpace(Title));

    internal TimeSpan GetInterpolatedPosition(DateTimeOffset utcNow) {
        if (Duration <= TimeSpan.Zero)
            return TimeSpan.Zero;
        if (State != MediaPlaybackState.Playing)
            return ClampTime(Position, TimeSpan.Zero, Duration);

        var elapsed = utcNow - PositionTimestamp;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        return ClampTime(Position + elapsed, TimeSpan.Zero, Duration);
    }

    static TimeSpan ClampTime(TimeSpan value, TimeSpan min, TimeSpan max) =>
        value < min ? min : value > max ? max : value;
}

internal sealed class MediaSessionService : IDisposable {
    const int DirtySession = 1 << 0;
    const int DirtyMedia = 1 << 1;
    const int DirtyPlayback = 1 << 2;
    const int DirtyTimeline = 1 << 3;
    const int DirtyAll = DirtySession | DirtyMedia | DirtyPlayback | DirtyTimeline;

    readonly object _gate = new();
    Action<MediaSessionSnapshot>? _updated;
    CancellationTokenSource? _runCts;
    Task? _workerTask;
    int _generation;
    bool _disposed;

    public MediaSessionSnapshot Current { get; private set; } = MediaSessionSnapshot.Empty;
    PublishedResourceReference? _cover;
    internal PublishedResourceReference? Cover => Current.CoverBytes is { Length: > 0 } bytes
        ? _cover ??= ResourceReference.Publish(bytes, "正在播放的封面", new(Traits: ["image"])) : null;

    public event Action<MediaSessionSnapshot>? Updated {
        add {
            if (value == null)
                return;
            bool shouldStart = false;
            lock (_gate) {
                if (_disposed)
                    return;
                bool first = _updated == null;
                _updated += value;
                if (first)
                    shouldStart = true;
            }
            if (shouldStart)
                StartWatcher();
        }
        remove {
            if (value == null)
                return;
            bool shouldStop = false;
            lock (_gate) {
                _updated -= value;
                if (_updated == null)
                    shouldStop = true;
            }
            if (shouldStop)
                StopWatcher();
        }
    }

    void StartWatcher() {
        if (!OperatingSystem.IsWindows())
            return;

        lock (_gate) {
            if (_disposed || _runCts != null)
                return;
            int gen = ++_generation;
            var cts = new CancellationTokenSource();
            _runCts = cts;
            _workerTask = Task.Run(() => RunWorkerAsync(gen, cts.Token));
        }
    }

    void StopWatcher() {
        CancellationTokenSource? cts;
        lock (_gate) {
            _generation++;
            cts = _runCts;
            _runCts = null;
        }
        if (cts != null) {
            try {
                cts.Cancel();
            } catch {
                // Ignore cancellation errors on shutdown
            }
            cts.Dispose();
        }
        Current = MediaSessionSnapshot.Empty;
        _cover = null;
    }

    async Task RunWorkerAsync(int generation, CancellationToken ct) {
        using var signal = new SemaphoreSlim(0, 1);
        int dirtyMask = DirtyAll;

        void MarkDirty(int flags) {
            Interlocked.Or(ref dirtyMask, flags);
            if (signal.CurrentCount == 0) {
                try {
                    signal.Release();
                } catch (SemaphoreFullException) {
                    // Already signaled
                }
            }
        }

        nint manager = 0;
        long currentSessionToken = 0;
        nint currentSessionHandler = 0;
        long sessionsToken = 0;
        nint sessionsHandler = 0;

        nint session = 0;
        long mediaToken = 0;
        nint mediaHandler = 0;
        long playbackToken = 0;
        nint playbackHandler = 0;
        long timelineToken = 0;
        nint timelineHandler = 0;

        string lastAppId = string.Empty;
        string lastTitle = string.Empty;
        string lastArtist = string.Empty;
        string lastAlbum = string.Empty;
        byte[]? lastCoverBytes = null;
        Color? lastCoverAccent = null;
        int coverRevision = 0;
        SmtcPlaybackStatus lastStatus = SmtcPlaybackStatus.Closed;
        TimeSpan lastStart = TimeSpan.Zero;
        TimeSpan lastEnd = TimeSpan.Zero;
        TimeSpan lastPos = TimeSpan.Zero;
        DateTimeOffset lastPosTime = DateTimeOffset.UtcNow;

        void DetachSession() {
            if (session != 0) {
                SmtcInterop.RemoveTypedEvent(session, 26, timelineToken, timelineHandler);
                SmtcInterop.RemoveTypedEvent(session, 28, playbackToken, playbackHandler);
                SmtcInterop.RemoveTypedEvent(session, 30, mediaToken, mediaHandler);
                SmtcInterop.Release(session);
                session = 0;
            }
            timelineToken = 0;
            timelineHandler = 0;
            playbackToken = 0;
            playbackHandler = 0;
            mediaToken = 0;
            mediaHandler = 0;
        }

        void DetachManager() {
            DetachSession();
            if (manager != 0) {
                SmtcInterop.RemoveTypedEvent(manager, 9, currentSessionToken, currentSessionHandler);
                SmtcInterop.RemoveTypedEvent(manager, 11, sessionsToken, sessionsHandler);
                SmtcInterop.Release(manager);
                manager = 0;
            }
            currentSessionToken = 0;
            currentSessionHandler = 0;
            sessionsToken = 0;
            sessionsHandler = 0;
        }

        void ResetTrackState() {
            lastAppId = string.Empty;
            lastTitle = string.Empty;
            lastArtist = string.Empty;
            lastAlbum = string.Empty;
            if (lastCoverBytes != null) {
                lastCoverBytes = null;
                lastCoverAccent = null;
                coverRevision++;
            }
            lastStatus = SmtcPlaybackStatus.Closed;
            lastStart = TimeSpan.Zero;
            lastEnd = TimeSpan.Zero;
            lastPos = TimeSpan.Zero;
            lastPosTime = DateTimeOffset.UtcNow;
        }

        try {
            SmtcInterop.EnsureWinRtInitialized();

            while (!ct.IsCancellationRequested) {
                try {
                    if (manager == 0) {
                        manager = await SmtcInterop.RequestSessionManagerAsync(ct).ConfigureAwait(false);
                        if (manager != 0) {
                            currentSessionToken = SmtcInterop.AddTypedEvent(
                                manager, 8, SmtcInterop.IID_Handler_CurrentSessionChanged,
                                (_, _) => MarkDirty(DirtyAll), out currentSessionHandler);
                            sessionsToken = SmtcInterop.AddTypedEvent(
                                manager, 10, SmtcInterop.IID_Handler_SessionsChanged,
                                (_, _) => MarkDirty(DirtySession), out sessionsHandler);
                            Interlocked.Or(ref dirtyMask, DirtyAll);
                        }
                    }

                    if (manager != 0) {
                        int flags = Interlocked.Exchange(ref dirtyMask, 0);
                        if ((flags & DirtySession) != 0 || session == 0) {
                            nint nextSession = SmtcInterop.GetCurrentSession(manager);
                            if (nextSession != session) {
                                DetachSession();
                                session = nextSession;
                                if (session != 0) {
                                    timelineToken = SmtcInterop.AddTypedEvent(
                                        session, 25, SmtcInterop.IID_Handler_TimelineChanged,
                                        (_, _) => MarkDirty(DirtyTimeline), out timelineHandler);
                                    playbackToken = SmtcInterop.AddTypedEvent(
                                        session, 27, SmtcInterop.IID_Handler_PlaybackInfoChanged,
                                        (_, _) => MarkDirty(DirtyPlayback | DirtyTimeline), out playbackHandler);
                                    mediaToken = SmtcInterop.AddTypedEvent(
                                        session, 29, SmtcInterop.IID_Handler_MediaPropertiesChanged,
                                        (_, _) => MarkDirty(DirtyMedia | DirtyTimeline), out mediaHandler);
                                    flags |= DirtyMedia | DirtyPlayback | DirtyTimeline;
                                } else {
                                    ResetTrackState();
                                    Publish(MediaSessionSnapshot.Empty, generation);
                                }
                            } else if (nextSession != 0) {
                                SmtcInterop.Release(nextSession);
                            }
                        }

                        if (session != 0) {
                            if (flags == 0)
                                flags = DirtyPlayback | DirtyTimeline;

                            if ((flags & DirtyPlayback) != 0)
                                lastStatus = SmtcInterop.GetPlaybackStatus(session);

                            if ((flags & DirtyTimeline) != 0) {
                                var timeline = SmtcInterop.GetTimelineProperties(session);
                                lastStart = timeline.StartTime;
                                lastEnd = timeline.EndTime;
                                lastPos = timeline.Position;
                                lastPosTime = timeline.LastUpdatedTime;
                            }

                            if ((flags & DirtyMedia) != 0) {
                                lastAppId = SmtcInterop.GetSourceAppUserModelId(session);
                                var props = await SmtcInterop.GetMediaPropertiesAsync(session, includeThumbnail: true, ct).ConfigureAwait(false);
                                lastTitle = props.Title;
                                lastArtist = props.Artist;
                                lastAlbum = props.AlbumTitle;

                                if (!BytesEqual(lastCoverBytes, props.ThumbnailBytes)) {
                                    lastCoverBytes = props.ThumbnailBytes;
                                    lastCoverAccent = ExtractDominantColor(lastCoverBytes);
                                    coverRevision++;
                                }
                            }

                            var duration = lastEnd > lastStart ? lastEnd - lastStart : TimeSpan.Zero;
                            var relPos = lastPos > lastStart ? lastPos - lastStart : TimeSpan.Zero;
                            if (duration > TimeSpan.Zero && relPos > duration)
                                relPos = duration;

                            var snapshot = new MediaSessionSnapshot(
                                MapState(lastStatus),
                                lastTitle,
                                lastArtist,
                                lastAlbum,
                                lastAppId,
                                relPos,
                                duration,
                                lastPosTime,
                                lastCoverBytes,
                                lastCoverAccent,
                                coverRevision);

                            Publish(snapshot, generation);
                        }
                    }
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                    break;
                } catch {
                    DetachManager();
                    ResetTrackState();
                    Publish(MediaSessionSnapshot.Empty, generation);
                }

                int waitMs = manager == 0 ? 2000 : session == 0 ? 6000 : 5000;
                bool wokeByEvent = await signal.WaitAsync(waitMs, ct).ConfigureAwait(false);
                if (wokeByEvent) {
                    // Coalesce burst event notifications (e.g., track change emits session+media+playback+timeline)
                    await Task.Delay(40, ct).ConfigureAwait(false);
                }
            }
        } catch (OperationCanceledException) {
            // Normal shutdown
        } finally {
            DetachManager();
        }
    }

    void Publish(MediaSessionSnapshot snapshot, int generation) {
        Dispatcher.UIThread.Post(() => {
            Action<MediaSessionSnapshot>? handlers;
            lock (_gate) {
                if (_disposed || generation != _generation)
                    return;
                if (SnapshotsEquivalent(Current, snapshot))
                    return;
                if (Current.CoverRevision != snapshot.CoverRevision) _cover = null;
                Current = snapshot;
                handlers = _updated;
            }
            handlers?.Invoke(snapshot);
        }, DispatcherPriority.Background);
    }

    static bool SnapshotsEquivalent(MediaSessionSnapshot a, MediaSessionSnapshot b) =>
        a.State == b.State &&
        a.Title == b.Title &&
        a.Artist == b.Artist &&
        a.Album == b.Album &&
        a.SourceAppId == b.SourceAppId &&
        a.Position == b.Position &&
        a.Duration == b.Duration &&
        a.PositionTimestamp == b.PositionTimestamp &&
        a.CoverRevision == b.CoverRevision;

    static MediaPlaybackState MapState(SmtcPlaybackStatus status) => status switch {
        SmtcPlaybackStatus.Playing => MediaPlaybackState.Playing,
        SmtcPlaybackStatus.Paused => MediaPlaybackState.Paused,
        SmtcPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
        _ => MediaPlaybackState.Idle
    };

    static bool BytesEqual(byte[]? a, byte[]? b) {
        if (ReferenceEquals(a, b))
            return true;
        if (a == null || b == null || a.Length != b.Length)
            return false;
        return a.AsSpan().SequenceEqual(b);
    }

    internal static Color? ExtractDominantColor(byte[]? coverBytes) {
        if (coverBytes == null || coverBytes.Length == 0)
            return null;

        try {
            using var data = SKData.CreateCopy(coverBytes);
            using var codec = SKCodec.Create(data);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return null;

            const int SampleSize = 24;
            var scaledDims = codec.GetScaledDimensions((float)SampleSize / Math.Max(codec.Info.Width, codec.Info.Height));
            var decodeInfo = new SKImageInfo(scaledDims.Width, scaledDims.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var decoded = new SKBitmap();
            if (!decoded.TryAllocPixels(decodeInfo))
                return null;
            if (codec.GetPixels(decodeInfo, decoded.GetPixels(), decodeInfo.RowBytes, new SKCodecOptions(0)) != SKCodecResult.Success)
                return null;

            var targetInfo = new SKImageInfo(SampleSize, SampleSize, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var sampled = new SKBitmap();
            if (!sampled.TryAllocPixels(targetInfo))
                return null;
            using (var srcPix = decoded.PeekPixels())
            using (var dstPix = sampled.PeekPixels()) {
                if (!srcPix.ScalePixels(dstPix, new SKSamplingOptions(SKFilterMode.Linear)))
                    return null;
            }

            // 12 hue buckets (each 30 deg) + 1 fallback chromatic-average bucket
            Span<double> bucketWeight = stackalloc double[12];
            Span<double> bucketR = stackalloc double[12];
            Span<double> bucketG = stackalloc double[12];
            Span<double> bucketB = stackalloc double[12];

            double totalR = 0, totalG = 0, totalB = 0, totalWeight = 0;

            var pixels = sampled.Pixels;
            foreach (var px in pixels) {
                if (px.Alpha < 128)
                    continue;
                byte r = px.Red, g = px.Green, b = px.Blue;
                byte max = Math.Max(r, Math.Max(g, b));
                byte min = Math.Min(r, Math.Min(g, b));
                if (max < 28 || min > 232)
                    continue;

                double chroma = (max - min) / 255.0;
                double luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                double midBias = 1.0 - Math.Abs(luma - 0.52) * 0.9;
                double weight = (0.15 + chroma * chroma * 3.5) * Math.Max(0.2, midBias);

                totalR += r * weight;
                totalG += g * weight;
                totalB += b * weight;
                totalWeight += weight;

                if (chroma > 0.12) {
                    int hueBucket = GetHueBucket(r, g, b, max, min);
                    bucketWeight[hueBucket] += weight;
                    bucketR[hueBucket] += r * weight;
                    bucketG[hueBucket] += g * weight;
                    bucketB[hueBucket] += b * weight;
                }
            }

            int bestBucket = -1;
            double bestWeight = 0;
            for (int i = 0; i < 12; i++) {
                if (bucketWeight[i] > bestWeight) {
                    bestWeight = bucketWeight[i];
                    bestBucket = i;
                }
            }

            byte outR, outG, outB;
            if (bestBucket >= 0 && bestWeight > 0) {
                outR = (byte)Math.Clamp(Math.Round(bucketR[bestBucket] / bestWeight), 0, 255);
                outG = (byte)Math.Clamp(Math.Round(bucketG[bestBucket] / bestWeight), 0, 255);
                outB = (byte)Math.Clamp(Math.Round(bucketB[bestBucket] / bestWeight), 0, 255);
            } else if (totalWeight > 0) {
                outR = (byte)Math.Clamp(Math.Round(totalR / totalWeight), 0, 255);
                outG = (byte)Math.Clamp(Math.Round(totalG / totalWeight), 0, 255);
                outB = (byte)Math.Clamp(Math.Round(totalB / totalWeight), 0, 255);
            } else {
                return null;
            }

            return BoostReadability(Color.FromRgb(outR, outG, outB));
        } catch {
            return null;
        }
    }

    static int GetHueBucket(byte r, byte g, byte b, byte max, byte min) {
        double delta = max - min;
        if (delta <= 0)
            return 0;
        double h;
        if (max == r)
            h = (g - b) / delta + (g < b ? 6 : 0);
        else if (max == g)
            h = (b - r) / delta + 2;
        else
            h = (r - g) / delta + 4;
        int bucket = (int)(h * 2.0) % 12;
        return bucket < 0 ? bucket + 12 : bucket;
    }

    static Color BoostReadability(Color c) {
        // Ensure accent isn't too dark to see against dark card backgrounds
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        if (max is > 0.01 and < 0.58) {
            double scale = 0.62 / max;
            r = Math.Min(1.0, r * scale);
            g = Math.Min(1.0, g * scale);
            b = Math.Min(1.0, b * scale);
        }
        return Color.FromRgb(
            (byte)Math.Round(r * 255),
            (byte)Math.Round(g * 255),
            (byte)Math.Round(b * 255));
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed)
                return;
            _disposed = true;
            _updated = null;
        }
        StopWatcher();
    }
}
