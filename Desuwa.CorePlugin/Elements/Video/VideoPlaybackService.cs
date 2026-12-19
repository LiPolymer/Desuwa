using System.ComponentModel;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Graphics;
using Desuwa.Media;

namespace Desuwa.CorePlugin.Elements.Video;

// Identity is the decoder lifetime, not the file name, display or scene ID.
public sealed class VideoPlaybackMetrics {
    internal FfmpegPlayer? Player { get; set; }
    public bool IsActive { get; internal set; }
    public string? Decoder { get; internal set; }
    public bool GpuOutput { get; internal set; }
    public long Updates => Player?.Updates ?? 0;
    public long Skipped => Player?.Skipped ?? 0;
    public long Published { get; internal set; }
    public long SoftwareBytes { get; internal set; }
}

internal sealed class VideoPlaybackService : IDisposable {
    readonly Dictionary<VideoElement, VideoPlayback> _players = new(ReferenceEqualityComparer.Instance);

    internal VideoPlayback Acquire(VideoElement element, ElementContext context, VideoView view) {
        if (!_players.TryGetValue(element, out var playback)) {
            playback = new VideoPlayback(element, context);
            _players.Add(element, playback);
        }
        playback.Attach(view);
        return playback;
    }

    internal void Release(VideoElement element, VideoView view) {
        var playback = _players[element];
        if (playback.Detach(view)) {
            _players.Remove(element);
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
    readonly VideoElement _model;
    readonly IServiceProvider _services;
    readonly bool _preview;
    readonly VideoSyncGroups _groups;
    VideoSyncClock? _clock;
    readonly List<VideoView> _views = [];
    Stream? _stream;
    double _rate;
    int _divisor = 1;
    bool _ended;

    internal VideoPlayback(VideoElement model, ElementContext context) {
        _model = model;
        _services = context.Services;
        _preview = context.Purpose == ScenePurpose.Preview;
        _groups = (VideoSyncGroups)_services.GetService(typeof(VideoSyncGroups))!;
        _clock = _groups.Join(model.SyncGroup.Trim());
        model.PropertyChanged += OnChanged;
    }

    internal VideoPlaybackMetrics? Metrics => _stream?.Metrics;
    internal VideoImage? Frame { get; private set; }
    internal bool Ready => Frame != null;
    internal bool Failed { get; private set; }
    VideoSettings Settings => new(_preview || _model.IsMuted, _model.Volume, _clock == null ? _model.PlaybackSpeed : 1, _model.IsLooping, _rate, _divisor);

    internal void Attach(VideoView view) => _views.Add(view);

    internal bool Detach(VideoView view) {
        _views.Remove(view);
        if (_views.Count == 0)
            return true;
        UpdateDemand();
        return false;
    }

    internal void UpdateDemand() {
        double rate = 0;
        int divisor = int.MaxValue;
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
        if (_stream == null && rate > 0 && !Failed && _model.Source is { } source) {
            var path = source.Resolve(_services);
            if (string.IsNullOrWhiteSpace(path)) {
                Failed = true;
                _model.SetMetadata(0, 0, 0, "找不到视频文件。");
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
            metrics.IsActive = Ready && _rate > 0 && !_ended;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        switch (e.PropertyName) {
            case nameof(VideoElement.SyncGroup):
                var clock = _groups.Join(_model.SyncGroup.Trim());
                if (clock == _clock)
                    break;
                _clock = clock;
                goto case nameof(VideoElement.Source);
            case nameof(VideoElement.Source):
            case nameof(VideoElement.DisableAlpha):
                Stop();
                Failed = _ended = false;
                _model.SetMetadata(0, 0, 0, null);
                foreach (var view in _views)
                    view.SourceChanged();
                UpdateDemand();
                break;
            case nameof(VideoElement.IsMuted):
            case nameof(VideoElement.Volume):
            case nameof(VideoElement.PlaybackSpeed):
            case nameof(VideoElement.IsLooping):
                ApplySettings();
                break;
            case nameof(VideoElement.Stretch):
            case nameof(VideoElement.InterpolationMode):
            case nameof(VideoElement.AlignmentX):
            case nameof(VideoElement.AlignmentY):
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
        _model.SetMetadata(info.Width, info.Height, info.Duration, info.Error);
        foreach (var view in _views) {
            if (Failed)
                view.SourceChanged();
            else
                view.InvalidateMeasure();
        }
    }

    void Publish(Bitmap bitmap) {
        Frame?.Release();
        Frame = new VideoImage(bitmap);
        UpdateActivity();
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
        bool _scheduled;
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
                _pending?.Dispose();
                _pending = frame;
                if (_scheduled)
                    return;
                _scheduled = true;
            }
            Dispatcher.UIThread.Post(Present, DispatcherPriority.Render);
        }

        async void Present() {
            while (true) {
                VideoFrame frame;
                lock (_gate) {
                    if (_pending == null) {
                        _scheduled = false;
                        return;
                    }
                    frame = _pending;
                    _pending = null;
                }
                using (frame) {
                    Bitmap bitmap;
                    try {
                        bitmap = await frame.TakeBitmapAsync();
                    } catch (GpuException ex) {
                        System.Diagnostics.Trace.TraceWarning("{0}", ex);
                        Metrics.Player?.UseSoftware();
                        continue;
                    }
                    if (_disposed || owner.Failed) {
                        bitmap.Dispose();
                        continue;
                    }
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
