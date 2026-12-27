using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Graphics;
using Desuwa.Media;
using Desuwa.CorePlugin.Elements.Media;

namespace Desuwa.CorePlugin.Elements.Video;

// Identity is the decoder lifetime, not the file name, display or scene ID.
internal sealed class VideoPlaybackMetrics {
    internal FfmpegPlayer? Player { get; set; }
    internal bool IsActive { get; set; }
    internal string? Decoder { get; set; }
    internal bool GpuOutput { get; set; }
    internal long Updates => Player?.Updates ?? 0;
    internal long Skipped => Player?.Skipped ?? 0;
    internal long Published { get; set; }
    long _replaced;
    internal long Replaced => Interlocked.Read(ref _replaced);
    internal void RecordReplacement() => Interlocked.Increment(ref _replaced);
    internal long ImportTicks { get; set; }
    internal long Imports { get; set; }
    internal long SoftwareBytes { get; set; }
}

internal sealed class VideoPlaybackService : IDisposable {
    readonly Dictionary<(MediaElement, ResourceReference?), VideoPlayback> _players = [];

    internal VideoPlayback Acquire(MediaElement element, ResourceReference? source, ElementContext context, MediaView view) {
        if (!_players.TryGetValue((element, source), out var playback)) {
            playback = new VideoPlayback(element, source, context);
            _players.Add((element, source), playback);
        }
        playback.Attach(view);
        return playback;
    }

    internal void Release(MediaElement element, VideoPlayback playback, MediaView view) {
        if (playback.Detach(view)) {
            _players.Remove((element, playback.Source));
            playback.Dispose();
        }
    }

    public void Dispose() {
        foreach (var playback in _players.Values)
            playback.Dispose();
        _players.Clear();
    }
}

// Only UI owners participate here. Avalonia keeps its own references to the
// immutable bitmap implementation for draw lists, including filter recordings.
internal sealed class VideoImage(Bitmap bitmap) {
    int _owners = 1;
    internal Bitmap Bitmap { get; } = bitmap;
    internal void Acquire() => _owners++;
    internal void Release() {
        if (--_owners == 0)
            Bitmap.Dispose();
    }
}

internal sealed class VideoPlayback : IDisposable {
    readonly MediaElement _model;
    readonly IServiceProvider _services;
    readonly bool _preview;
    readonly VideoSyncGroups _groups;
    VideoSyncClock? _clock;
    readonly List<MediaView> _views = [];
    Stream? _stream;
    double _rate;
    double _divisor = 1;
    bool _ended;

    internal ResourceReference? Source { get; }

    internal VideoPlayback(MediaElement model, ResourceReference? source, ElementContext context) {
        Source = source;
        _model = model;
        _services = context.Services;
        _preview = context.Purpose == ScenePurpose.Preview;
        _groups = _services.Require<VideoSyncGroups>();
        _clock = _groups.Join(model.SyncGroup.Trim());
        model.PropertyChanged += OnChanged;
    }

    internal VideoPlaybackMetrics? Metrics => _stream?.Metrics;
    internal VideoImage? Frame { get; private set; }
    internal bool Ready => Frame != null;
    internal bool Failed { get; private set; }
    PlaybackOptions _options;
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    VideoSettings Settings => new(_preview || _options.Muted || !_options.Playing, _options.Volume,
        _clock == null ? _options.Speed : 1, _options.Loop, _options.Playing || !Ready ? _rate : 0, _divisor);

    internal void Configure(PlaybackOptions options) {
        if (options == _options) return;
        _options = options;
        ApplySettings();
    }

    internal void Attach(MediaView view) => _views.Add(view);

    internal bool Detach(MediaView view) {
        _views.Remove(view);
        if (_views.Count == 0)
            return true;
        UpdateDemand();
        return false;
    }

    internal void UpdateDemand() {
        double rate = 0;
        double divisor = double.PositiveInfinity;
        Compositor? compositor = null;
        foreach (var view in _views) {
            if (view.Demand > 0) {
                rate = Math.Max(rate, view.Demand);
                divisor = Math.Min(divisor, view.OutputDivisor);
                compositor ??= ElementComposition.GetElementVisual(view)?.Compositor;
            }
        }
        if (rate == 0)
            divisor = _divisor;
        bool changed = _rate != rate || _divisor != divisor;
        _rate = rate;
        _divisor = divisor;
        if (_stream == null && rate > 0 && !Failed && Source != null) {
            var path = (Source as FileReference).Resolve(_services);
            if (string.IsNullOrWhiteSpace(path)) {
                Failed = true;
                _model.SetMetadata(0, 0, 0, Source is FileReference ? "找不到视频文件。" : "视频播放需要文件来源。");
                return;
            }
            _stream = new Stream(this);
            _stream.Start(path, _model.DisableAlpha, compositor ?? Compositor.TryGetDefaultCompositor(), _clock);
        } else if (changed)
            ApplySettings();
    }

    void ApplySettings() {
        _stream?.Metrics.Player?.Update(Settings);
        UpdateActivity();
    }

    void UpdateActivity() {
        if (Metrics is { } metrics)
            metrics.IsActive = Ready && _rate > 0 && _options.Playing && !_ended;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        switch (e.PropertyName) {
            case nameof(MediaElement.SyncGroup):
                var clock = _groups.Join(_model.SyncGroup.Trim());
                if (clock == _clock)
                    break;
                _clock = clock;
                goto case nameof(MediaElement.DisableAlpha);
            case nameof(MediaElement.DisableAlpha):
                Stop();
                Failed = _ended = false;
                _model.SetMetadata(0, 0, 0, null);
                foreach (var view in _views)
                    view.SourceChanged();
                UpdateDemand();
                break;
            case nameof(MediaElement.Stretch):
            case nameof(MediaElement.InterpolationMode):
            case nameof(MediaElement.AlignmentX):
            case nameof(MediaElement.AlignmentY):
                foreach (var view in _views)
                    view.InvalidateImage();
                break;
        }
    }

    void OnMetadata(VideoInfo info) {
        _ended = info.Ended;
        Failed = info.Error != null;
        if (Failed) {
            Frame?.Release();
            Frame = null;
        }
        UpdateActivity();
        Width = info.Width;
        Height = info.Height;
        _model.SetMetadata(info.Width, info.Height, info.Duration, info.Error, info.Width > 0 ? info.HasAudio : null);
        foreach (var view in _views) {
            if (Failed)
                view.SourceChanged();
            else
                view.InvalidateMeasure();
        }
    }

    void Publish(Bitmap bitmap) {
        bool first = Frame == null;
        Frame?.Release();
        Frame = new VideoImage(bitmap);
        if (first && !_options.Playing) ApplySettings();
        else UpdateActivity();
        foreach (var view in _views)
            view.FrameAvailable();
    }

    void Stop() {
        _stream?.Dispose();
        _stream = null;
        Frame?.Release();
        Frame = null;
    }

    public void Dispose() {
        _model.PropertyChanged -= OnChanged;
        Stop();
    }

    // One mailbox per file. Never wait on the UI from a decoder callback or let
    // slow composition build a queue. Old streams cannot publish into new ones.
    sealed class Stream(VideoPlayback owner) : IDisposable {
        readonly Lock _gate = new();
        VideoFrame? _pending;
        // Two imports can overlap the compositor round trip. The third texture
        // remains available for the producer; only the newest waiting frame wins.
        const int MaxImports = 2;
        int _scheduled;
        long _submitted, _published;
        bool _disposed;
        internal VideoPlaybackMetrics Metrics { get; } = new();

        internal async void Start(string path, bool disableAlpha, Compositor? compositor, VideoSyncClock? clock) {
            var bridge = compositor == null ? null : await GpuBridge.TryCreateAsync(compositor);
            if (!_disposed)
                Metrics.Player = new FfmpegPlayer(path, owner.Settings, bridge, Receive, Metadata, disableAlpha: disableAlpha, syncClock: clock);
        }

        void Metadata(VideoInfo info) => Dispatcher.UIThread.Post(() => {
            if (!_disposed) {
                Metrics.Decoder = info.Decoder;
                owner.OnMetadata(info);
            }
        });

        void Receive(VideoFrame frame) {
            lock (_gate) {
                if (_disposed) {
                    frame.Dispose();
                    return;
                }
                var replaced = _pending;
                _pending = frame;
                if (replaced != null) {
                    Metrics.RecordReplacement();
                    replaced.Dispose();
                    return;
                }
                if (_scheduled >= (frame.IsGpu ? MaxImports : 1))
                    return;
                _scheduled++;
            }
            Dispatcher.UIThread.Post(Present, DispatcherPriority.Render);
        }

        async void Present() {
            while (true) {
                VideoFrame frame;
                lock (_gate) {
                    if (_pending == null) {
                        _scheduled--;
                        return;
                    }
                    frame = _pending;
                    _pending = null;
                }
                long sequence = ++_submitted;
                using (frame) {
                    Bitmap bitmap;
                    try {
                        long start = frame.IsGpu ? Stopwatch.GetTimestamp() : 0;
                        bitmap = await frame.TakeBitmapAsync();
                        if (frame.IsGpu) {
                            Metrics.ImportTicks += Stopwatch.GetTimestamp() - start;
                            Metrics.Imports++;
                        }
                    } catch (GpuException ex) {
                        System.Diagnostics.Trace.TraceWarning("{0}", ex);
                        Metrics.Player?.UseSoftware();
                        continue;
                    }
                    if (_disposed || owner.Failed || sequence < _published) {
                        bitmap.Dispose();
                        continue;
                    }
                    _published = sequence;
                    Metrics.GpuOutput = frame.IsGpu;
                    Metrics.Published++;
                    if (!frame.IsGpu)
                        Metrics.SoftwareBytes += (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
                    owner.Publish(bitmap);
                }
            }
        }

        public void Dispose() {
            lock (_gate) {
                _disposed = true;
                _pending?.Dispose();
                _pending = null;
            }
            Metrics.IsActive = false;
            Metrics.Player?.Dispose();
        }
    }
}
