using System.ComponentModel;
using System.Runtime.InteropServices;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Video;

// Identity is the decoder lifetime, not the file name, display or scene ID.
public sealed class VideoPlaybackMetrics {
    public bool IsActive { get; internal set; }
    public long Queries { get; internal set; }
    public long EmptyQueries { get; internal set; }
    public long TransferredFrames { get; internal set; }
    public long CopiedBytes { get; internal set; }
}

internal sealed class VideoPlaybackService : IDisposable {
    readonly Dictionary<VideoElement, VideoPlayback> _players = new(ReferenceEqualityComparer.Instance);

    internal VideoPlayback Acquire(VideoElement element, ElementContext context, VideoView view) {
        if (!_players.TryGetValue(element, out var playback)) {
            playback = new VideoPlayback(element, context.Clock, context.Purpose == ScenePurpose.Preview);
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

internal sealed class VideoPlayback : IDisposable {
    readonly VideoElement _model;
    readonly bool _preview;
    readonly SceneClock _clock;
    readonly SceneWakeup _poll;
    readonly List<VideoView> _views = [];
    readonly VideoCadence _cadence = new();
    WindowsVideoPlayer? _player;
    double _rate;
    bool _failed;

    internal VideoPlayback(VideoElement model, SceneClock clock, bool preview) {
        _model = model;
        _preview = preview;
        _clock = clock;
        _poll = clock.CreateWakeup(Poll);
        model.PropertyChanged += OnChanged;
    }

    internal VideoPlaybackMetrics? Metrics => OperatingSystem.IsWindows() ? _player?.Metrics : null;
    internal VideoFrame? Frame => OperatingSystem.IsWindows() ? _player?.Frame : null;
    internal bool Ready => OperatingSystem.IsWindows() && _player is { IsReady: true, HasError: false };
    internal bool Failed => _failed || OperatingSystem.IsWindows() && _player is { HasError: true };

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
        foreach (var view in _views)
            rate = Math.Max(rate, view.Demand);
        if (rate == _rate)
            return;
        _rate = rate;
        if (!OperatingSystem.IsWindows()) {
            _failed = true;
            _model.SetMetadata(0, 0, 0, "视频壁纸仅支持 Windows 平台。");
            return;
        }
        if (rate > 0 && _player == null && !_failed)
            Load();
        else {
            _player?.SetPaused(rate == 0);
            SetPolling();
        }
    }

    void Load() {
        if (!OperatingSystem.IsWindows())
            return;
        // A fresh engine on source changes also isolates delayed native callbacks
        // from the previous file. No other model change needs to restart playback.
        _poll.Cancel();
        _player?.Dispose();
        _player = null;
        _failed = false;
        _model.SetMetadata(0, 0, 0, null);
        foreach (var view in _views)
            view.SourceChanged();
        if (_rate == 0 || string.IsNullOrWhiteSpace(_model.Path))
            return;
        try {
            var player = _player = new WindowsVideoPlayer();
            player.FrameReady += Publish;
            player.MetadataChanged += OnMetadata;
            player.SetMuted(_preview || _model.IsMuted);
            player.SetVolume(_model.Volume);
            player.SetLoop(_model.IsLooping);
            player.SetPlaybackSpeed(_model.PlaybackSpeed);
            player.Load(_model.Path);
        } catch (Exception ex) when (ex is COMException or EntryPointNotFoundException or DllNotFoundException or PlatformNotSupportedException) {
            _player?.Dispose();
            _player = null;
            _failed = true;
            _model.SetMetadata(0, 0, 0, $"无法初始化视频解码器：{ex.Message}");
            foreach (var view in _views)
                view.SourceChanged();
        }
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (!OperatingSystem.IsWindows())
            return;
        switch (e.PropertyName) {
            case nameof(VideoElement.Path):
                Load();
                break;
            case nameof(VideoElement.IsMuted):
                _player?.SetMuted(_preview || _model.IsMuted);
                break;
            case nameof(VideoElement.Volume):
                _player?.SetVolume(_model.Volume);
                break;
            case nameof(VideoElement.PlaybackSpeed):
                _player?.SetPlaybackSpeed(_model.PlaybackSpeed);
                SetPolling();
                break;
            case nameof(VideoElement.IsLooping):
                _player?.SetLoop(_model.IsLooping);
                SetPolling();
                break;
            case nameof(VideoElement.Stretch):
            case nameof(VideoElement.AlignmentX):
            case nameof(VideoElement.AlignmentY):
                foreach (var view in _views)
                    view.InvalidateVisual();
                break;
        }
    }

    void OnMetadata() {
        if (!OperatingSystem.IsWindows() || _player is not { } player)
            return;
        var error = player.HasError ? "无法播放该视频，请确认文件存在且系统支持该格式。" : null;
        _model.SetMetadata(player.VideoWidth, player.VideoHeight, player.DurationSeconds, error);
        foreach (var view in _views) {
            if (player.HasError)
                view.SourceChanged();
            else
                view.InvalidateMeasure();
        }
        SetPolling();
    }

    void SetPolling() {
        _poll.Cancel();
        if (!OperatingSystem.IsWindows() || _player is not { } player)
            return;
        player.Metrics.IsActive = _rate > 0 && Ready && !player.Ended;
        if (player.Metrics.IsActive)
            _poll.Schedule(_cadence.Reset(_clock.Elapsed, _rate));
    }

    void Poll() {
        if (!OperatingSystem.IsWindows() || _player is not { Metrics.IsActive: true } player)
            return;
        var updated = player.TryTransferFrame(out long pts);
        var speed = _model.PlaybackSpeed;
        double? position = updated && _cadence.Observe(pts, speed) ? player.Position : null;
        _poll.Schedule(_cadence.Next(_clock.Elapsed, updated, speed, position));
        if (updated)
            Publish();
    }

    void Publish() {
        foreach (var view in _views)
            view.FrameAvailable();
    }

    public void Dispose() {
        _model.PropertyChanged -= OnChanged;
        _poll.Dispose();
        if (OperatingSystem.IsWindows())
            _player?.Dispose();
        _player = null;
    }
}
