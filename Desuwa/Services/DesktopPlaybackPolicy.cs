using System;
using System.Collections.Generic;
using Avalonia.Threading;
using Desuwa.Coup;
using Desuwa.Framework.Runtime;
using Desuwa.Models;

namespace Desuwa.Services;

internal sealed class DesktopPlaybackPolicy {
    readonly AppSettings _settings;
    readonly IReadOnlyDictionary<nint, MountedMonitor> _mounted;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Dictionary<nint, PauseReason> _paused = [];
    readonly List<MonitorInfo> _candidates = [];
    readonly Action _changed;

    internal WallpaperPausePolicy PausePolicy { get; set; }
    internal int TargetFps { get; set; }
    internal int PausedCount => _paused.Count;
    internal bool IsPaused(nint monitorId) => _paused.ContainsKey(monitorId);
    internal PauseReason Reason(nint monitorId) => _paused.GetValueOrDefault(monitorId);

    internal DesktopPlaybackPolicy(AppSettings settings, IReadOnlyDictionary<nint, MountedMonitor> mounted, Action changed) {
        _settings = settings;
        _mounted = mounted;
        _changed = changed;
        PausePolicy = settings.PausePolicy;
        TargetFps = FrameRateLimits.Normalize(settings.TargetFps);
        _timer.Tick += (_, _) => Evaluate();
    }

    internal int? GetOverride(string persistentId) =>
        _settings.DisplayTargetFps.TryGetValue(persistentId, out var fps) && FrameRateLimits.IsValid(fps) ? fps : null;

    internal bool SetOverride(string persistentId, int? value) {
        if (value.HasValue) {
            int fps = FrameRateLimits.Normalize(value.Value);
            if (GetOverride(persistentId) == fps)
                return false;
            _settings.DisplayTargetFps[persistentId] = fps;
        } else if (!_settings.DisplayTargetFps.Remove(persistentId)) {
            return false;
        }
        _settings.Save();
        return true;
    }

    internal void Configure(SceneSurface surface, string persistentId, double refreshRateHz) {
        int fps = GetOverride(persistentId) ?? TargetFps;
        surface.DisplayRefreshRateHz = refreshRateHz;
        surface.FrameRateMode = FrameRateLimits.GetMode(fps);
        if (surface.FrameRateMode == FrameRateMode.Fixed)
            surface.TargetFps = FrameRateLimits.GetFixedFps(fps);
    }

    internal void RefreshPacing(IReadOnlyList<MonitorInfo> monitors) {
        foreach (var monitor in monitors) {
            if (_mounted.TryGetValue(monitor.MonitorId, out var entry))
                Configure(entry.Surface, entry.PersistentId, monitor.RefreshRateHz);
        }
    }

    internal void Update(IReadOnlyList<MonitorInfo>? monitors, string? editingSceneId) {
        _candidates.Clear();
        if (monitors != null && PausePolicy != WallpaperPausePolicy.Never) {
            foreach (var monitor in monitors) {
                if (_mounted.TryGetValue(monitor.MonitorId, out var entry) && entry.SceneId != editingSceneId)
                    _candidates.Add(monitor);
            }
        }
        _timer.IsEnabled = _candidates.Count != 0;
        Evaluate();
    }

    void Evaluate() {
        if (_candidates.Count > 0 && OperatingSystem.IsWindows())
            WallpaperPauseMonitor.EvaluatePausedMonitors(_candidates, PausePolicy, _paused);
        else
            _paused.Clear();

        bool changed = false;
        foreach (var (id, entry) in _mounted) {
            bool paused = IsPaused(id);
            if (entry.Surface.IsAutomaticallyPaused == paused)
                continue;
            entry.Surface.SetAutomaticPause(paused);
            changed = true;
        }
        if (changed)
            _changed();
    }

    internal void Stop() {
        _timer.Stop();
        _candidates.Clear();
        _paused.Clear();
    }
}
