using System;
using System.Collections.Generic;
using System.Diagnostics;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.Framework.Runtime;

namespace Desuwa.Services;

internal readonly record struct DisplayMetrics(string? Scene, int SharedBy, PauseReason Pause, bool Running,
    double? Updates, int Videos, int Ready, int Errors, double? VideoFrames);

// Read on the UI thread. A monitor handle or scene ID can survive a reload;
// only counters from the same live surface and video views are comparable.
internal sealed class DesktopSampler(IReadOnlyDictionary<nint, MountedMonitor> mounted,
    DesktopPlaybackPolicy playback, SceneLibrary library) {
    sealed class Counters {
        internal readonly Dictionary<SceneSurface, long> Surfaces = [];
        internal readonly Dictionary<VideoView, long> Videos = [];
        internal long Timestamp;
    }

    Counters _last = new(), _current = new();

    internal void Sample(IReadOnlyList<DisplayInfo> displays, Span<DisplayMetrics> results) {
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
            _current.Surfaces.Add(surface, frames);
            double? updates = _last.Surfaces.TryGetValue(surface, out var previous) && seconds > 0
                ? (frames - previous) / seconds : null;
            int videos = 0, ready = 0, errors = 0;
            double? transferred = 0;
            foreach (var host in surface.Hosts) {
                if (host.View is not VideoView video)
                    continue;
                videos++;
                if (video.HasError)
                    errors++;
                else if (video.IsReady)
                    ready++;
                _current.Videos.Add(video, video.TransferredFrames);
                if (_last.Videos.TryGetValue(video, out var before) && seconds > 0)
                    transferred += (video.TransferredFrames - before) / seconds;
                else
                    transferred = null;
            }

            results[i] = new DisplayMetrics(SceneName(entry.SceneId), entry.Instance.SurfaceCount,
                playback.Reason(display.MonitorId), surface.IsFrameLoopRunning, updates,
                videos, ready, errors, transferred);
        }
        (_last, _current) = (_current, _last);
        _current.Surfaces.Clear();
        _current.Videos.Clear();
    }

    string SceneName(string sceneId) {
        foreach (var preset in library.Presets) {
            if (preset.Id == sceneId)
                return preset.Name;
        }
        return sceneId;
    }
}
