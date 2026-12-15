using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.Framework.Runtime;

namespace Desuwa.Services;

internal readonly record struct DisplayMetrics(string? Scene, int SharedBy, PauseReason Pause, bool Running,
    double? Updates, int Videos, int Ready, int Errors, double? VideoFrames);

internal readonly record struct VideoProducerMetrics(int ActivePlayers, int Players, int GpuOutputs, string DecoderSummary,
    double? UpdatesPerSecond, double? SkippedPerSecond, double? PublishedPerSecond, double? SoftwareBytesPerSecond);

// Read on the UI thread. Screens receive frames independently, but several
// views (even on different screens) can consume one player's published images.
internal sealed class DesktopSampler(IReadOnlyDictionary<nint, MountedMonitor> mounted,
    DesktopPlaybackPolicy playback, SceneLibrary library) {
    readonly record struct SurfaceCounters(long Frames, int Videos);
    readonly record struct ViewCounters(SceneSurface Surface, VideoPlaybackMetrics? Player, long Presented);
    readonly record struct PlayerCounters(long Updates, long Skipped, long Published, long SoftwareBytes);

    sealed class Counters {
        internal readonly Dictionary<SceneSurface, SurfaceCounters> Surfaces = [];
        internal readonly Dictionary<VideoView, ViewCounters> Videos = [];
        internal readonly Dictionary<VideoPlaybackMetrics, PlayerCounters> Players = new(ReferenceEqualityComparer.Instance);
        internal long Timestamp;
    }

    Counters _last = new(), _current = new();
    readonly Dictionary<(string? Decoder, bool? GpuOutput), int> _decoders = [];

    internal VideoProducerMetrics Sample(IReadOnlyList<DisplayInfo> displays, Span<DisplayMetrics> results) {
        _current.Timestamp = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_last.Timestamp, _current.Timestamp).TotalSeconds;
        for (int i = 0; i < displays.Count; i++) {
            var display = displays[i];
            if (!mounted.TryGetValue(display.MonitorId, out var entry) ||
                !string.Equals(entry.PersistentId, display.PersistentId, StringComparison.OrdinalIgnoreCase)) {
                results[i] = default;
                continue;
            }

            var surface = entry.Surface;
            var frames = surface.DeliveredFrames;
            double? updates = _last.Surfaces.TryGetValue(surface, out var previous) && seconds > 0
                ? (frames - previous.Frames) / seconds : null;
            int videos = 0, ready = 0, errors = 0;
            long? presented = 0;
            foreach (var host in surface.Hosts) {
                if (host.View is not VideoView video)
                    continue;
                videos++;
                if (video.HasError)
                    errors++;
                else if (video.IsReady)
                    ready++;

                var player = video.Playback;
                var count = video.PresentedFrames;
                _current.Videos.Add(video, new(surface, player, count));
                if (_last.Videos.TryGetValue(video, out var before) && ReferenceEquals(before.Surface, surface) &&
                    ReferenceEquals(before.Player, player) && count >= before.Presented)
                    presented += count - before.Presented;
                else
                    presented = null;

                if (player != null && !_current.Players.ContainsKey(player))
                    _current.Players.Add(player, new(player.Updates, player.Skipped,
                        player.Published, player.SoftwareBytes));
            }

            _current.Surfaces.Add(surface, new(frames, videos));
            results[i] = new DisplayMetrics(SceneName(entry.SceneId), entry.Instance.Session.SurfaceCount,
                playback.Reason(display.MonitorId), surface.IsFrameLoopRunning, updates,
                videos, ready, errors, previous.Videos == videos && seconds > 0 ? presented / seconds : null);
        }
        var producers = ReadProducers(seconds);
        (_last, _current) = (_current, _last);
        _current.Surfaces.Clear();
        _current.Videos.Clear();
        _current.Players.Clear();
        return producers;
    }

    VideoProducerMetrics ReadProducers(double seconds) {
        int active = 0, gpu = 0, total = _current.Players.Count;
        // A partial delta would understate work when a player disappeared or
        // was replaced. Changing only the mirrors leaves this interval valid.
        bool comparable = _last.Timestamp != 0 && seconds > 0 && total == _last.Players.Count;
        long updates = 0, skipped = 0, published = 0, bytes = 0;
        _decoders.Clear();
        foreach (var (player, now) in _current.Players) {
            if (player.IsActive)
                active++;
            if (player.GpuOutput)
                gpu++;
            (string?, bool?) decoder = (player.Decoder, player.Published > 0 ? player.GpuOutput : null);
            _decoders[decoder] = _decoders.GetValueOrDefault(decoder) + 1;
            if (!comparable || !_last.Players.TryGetValue(player, out var before)) {
                comparable = false;
                continue;
            }
            updates += now.Updates - before.Updates;
            skipped += now.Skipped - before.Skipped;
            published += now.Published - before.Published;
            bytes += now.SoftwareBytes - before.SoftwareBytes;
        }
        string decoderSummary = _decoders.Count == 0 ? "—" : string.Join(" · ", _decoders
            .OrderBy(group => group.Key.Decoder, StringComparer.Ordinal).ThenBy(group => group.Key.GpuOutput)
            .Select(group => {
                var (decoder, output) = group.Key;
                var outputName = output switch { true => "GPU", false => "软件", null => "未出帧" };
                return $"{decoder ?? "未知"} / {outputName} ×{group.Value}";
            }));
        return comparable
            ? new(active, total, gpu, decoderSummary, updates / seconds, skipped / seconds, published / seconds, bytes / seconds)
            : new(active, total, gpu, decoderSummary, null, null, null, null);
    }

    string SceneName(string sceneId) {
        foreach (var preset in library.Presets) {
            if (preset.Id == sceneId)
                return preset.Name;
        }
        return sceneId;
    }
}
