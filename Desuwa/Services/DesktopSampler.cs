using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Desuwa.Framework.Runtime;

namespace Desuwa.Services;

internal readonly record struct DisplayMetrics(string? Scene, int SharedBy, PauseReason Pause, bool Running,
    double? Updates, string? Details);

// Read on the UI thread. Plugin-specific metrics come from registered IDiagnosticsProbe instances.
internal sealed class DesktopSampler : IDisposable {
    readonly IReadOnlyDictionary<nint, MountedMonitor> _mounted;
    readonly DesktopPlaybackPolicy _playback;
    readonly SceneLibrary _library;
    readonly IReadOnlyList<IDiagnosticsProbe> _probes;
    readonly List<SceneSurface> _surfaces = [];
    SceneSurface?[] _displaySurfaces = [];
    Dictionary<SceneSurface, long> _lastFrames = [], _currentFrames = [];
    long _lastTimestamp;
    bool _disposed;

    internal DesktopSampler(IReadOnlyDictionary<nint, MountedMonitor> mounted,
        DesktopPlaybackPolicy playback, SceneLibrary library) {
        _mounted = mounted;
        _playback = playback;
        _library = library;
        _probes = library.Registry.CreateDiagnosticsProbes();
    }

    internal IReadOnlyList<DiagnosticsContribution> Sample(IReadOnlyList<DisplayInfo> displays, Span<DisplayMetrics> results) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long timestamp = Stopwatch.GetTimestamp();
        double elapsedSeconds = _lastTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_lastTimestamp, timestamp).TotalSeconds;
        _lastTimestamp = timestamp;
        _surfaces.Clear();
        if (_displaySurfaces.Length < displays.Count)
            Array.Resize(ref _displaySurfaces, displays.Count);

        for (int i = 0; i < displays.Count; i++) {
            var display = displays[i];
            if (!_mounted.TryGetValue(display.MonitorId, out var entry) ||
                !string.Equals(entry.PersistentId, display.PersistentId, StringComparison.OrdinalIgnoreCase)) {
                _displaySurfaces[i] = null;
                results[i] = default;
                continue;
            }

            var surface = entry.Surface;
            _displaySurfaces[i] = surface;
            _surfaces.Add(surface);

            var frames = surface.DeliveredFrames;
            double? updates = elapsedSeconds > 0 && _lastFrames.TryGetValue(surface, out var previous)
                ? (frames - previous) / elapsedSeconds : null;
            _currentFrames[surface] = frames;
            results[i] = new DisplayMetrics(SceneName(entry.SceneId), entry.Instance.Session.SurfaceCount,
                _playback.Reason(display.MonitorId), surface.IsFrameLoopRunning, updates, Details: null);
        }

        IReadOnlyList<DiagnosticsContribution> contributions = _probes.Count == 0
            ? []
            : SampleProbes(displays.Count, results, elapsedSeconds);
        (_lastFrames, _currentFrames) = (_currentFrames, _lastFrames);
        _currentFrames.Clear();
        return contributions;
    }

    List<DiagnosticsContribution> SampleProbes(int count, Span<DisplayMetrics> results, double elapsedSeconds) {
        var contributions = new List<DiagnosticsContribution>(_probes.Count);
        List<string>?[]? details = null;
        foreach (var probe in _probes) {
            if (probe.Sample(_surfaces, elapsedSeconds) is not { } contribution)
                continue;
            contributions.Add(contribution);
            if (contribution.SurfaceSummaries is not { Count: > 0 } summaries)
                continue;
            for (int i = 0; i < count; i++) {
                if (_displaySurfaces[i] is { } surface && summaries.TryGetValue(surface, out var summary) &&
                    !string.IsNullOrEmpty(summary)) {
                    details ??= new List<string>?[count];
                    (details[i] ??= []).Add(summary);
                }
            }
        }

        if (details != null) {
            for (int i = 0; i < count; i++) {
                if (details[i] is { Count: > 0 } list)
                    results[i] = results[i] with { Details = string.Join(" · ", list) };
            }
        }

        return contributions;
    }

    string SceneName(string sceneId) {
        foreach (var preset in _library.Presets) {
            if (preset.Id == sceneId)
                return preset.Name;
        }
        return sceneId;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        List<Exception>? errors = null;
        foreach (var probe in _probes) {
            try {
                probe.Dispose();
            } catch (Exception ex) {
                (errors ??= []).Add(ex);
            }
        }
        _surfaces.Clear();
        _lastFrames.Clear();
        _currentFrames.Clear();
        if (errors is { Count: 1 })
            ExceptionDispatchInfo.Throw(errors[0]);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }
}
