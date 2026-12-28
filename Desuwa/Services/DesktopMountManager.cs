using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Desuwa.Coup;
using Desuwa.Framework.Runtime;
using Desuwa.Views;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

internal sealed class MountedMonitor(MonitorInfo monitor, SceneRuntimeInstance instance, DesktopWindow window, SceneSurface surface) {
    internal nint MonitorId => monitor.MonitorId;
    internal string PersistentId => DisplayAssignmentStore.PersistentId(monitor);
    internal string SceneId => Instance.SceneId;
    internal DesktopWindow Window => window;
    internal SceneRuntimeInstance Instance { get; set; } = instance;
    internal SceneSurface Surface { get; set; } = surface;
}

// A window owns exactly one surface. Keep the old one until every target and the
// persistent assignment have succeeded, including when reloading the same scene ID.
internal sealed class DesktopMountManager(SceneRuntimePool pool, Action pointerChanged, Action<string> finishEditing,
    Action<string, Action> closed, Action<string> mounted) {
    readonly ILogger _log = AppLogging.CreateLogger<DesktopMountManager>();
    readonly Dictionary<nint, MountedMonitor> _entries = [];
    internal IReadOnlyDictionary<nint, MountedMonitor> Entries => _entries;

    internal DesktopWindow? Create(MonitorInfo monitor, string sceneId, DesktopPlaybackPolicy playback, out string? error) {
        var instance = pool.Acquire(sceneId, out error);
        if (instance == null)
            return null;
        SceneSurface? surface = null;
        try {
            surface = instance.Session.CreateSurface(monitor.DeviceName);
            playback.Configure(surface, DisplayAssignmentStore.PersistentId(monitor), monitor.RefreshRateHz);
            var window = new DesktopWindow {
                Title = $"Desuwa · {(string.IsNullOrWhiteSpace(monitor.FriendlyName) ? monitor.DeviceName : monitor.FriendlyName)}",
                Content = surface
            };
            var entry = new MountedMonitor(monitor, instance, window, surface);
            _entries.Add(monitor.MonitorId, entry);
            ObserveMount(entry, surface);
            surface.PointerPreviewRequirementChanged += pointerChanged;
            window.Closing += (_, args) => {
                if (args.CloseReason == WindowCloseReason.WindowClosing)
                    finishEditing(entry.SceneId);
            };
            window.Closed += (_, _) => {
                if (IsCurrent(entry))
                    _entries.Remove(entry.MonitorId);
                var closingInstance = entry.Instance;
                var closingSurface = entry.Surface;
                closingSurface.PointerPreviewRequirementChanged -= pointerChanged;
                _log.LogDebug("Closed wallpaper surface for scene '{SceneId}' on '{Display}'.", closingInstance.SceneId, monitor.DeviceName);
                closed(closingInstance.SceneId, () => pool.ReleaseSurface(closingInstance, closingSurface));
            };
            _log.LogInformation("Mounted scene '{SceneId}' on display '{Display}' ({Width}x{Height}@{Refresh}Hz).",
                sceneId, monitor.DeviceName, monitor.MonitorBounds.Width, monitor.MonitorBounds.Height, monitor.RefreshRateHz);
            return window;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            _log.LogError(ex, "Failed to create wallpaper surface for scene '{SceneId}' on display '{Display}'.", sceneId, monitor.DeviceName);
            error = $"无法创建壁纸表面：{ex.Message}";
            if (surface == null)
                pool.ReleaseIfUnused(sceneId);
            else
                Release(instance, surface);
            return null;
        }
    }

    void ObserveMount(MountedMonitor entry, SceneSurface surface) {
        surface.Loaded += (_, _) => {
            if (IsCurrent(entry) && entry.Surface == surface && !entry.Instance.IsReadOnly)
                mounted(entry.SceneId);
        };
    }

    bool IsCurrent(MountedMonitor entry) =>
        _entries.TryGetValue(entry.MonitorId, out var current) && ReferenceEquals(current, entry);

    void Release(SceneRuntimeInstance instance, SceneSurface surface) {
        surface.PointerPreviewRequirementChanged -= pointerChanged;
        pool.ReleaseSurface(instance, surface);
    }

    internal Swap BeginSwap(DesktopPlaybackPolicy playback) => new(this, playback, pointerChanged);

    internal sealed class Swap(DesktopMountManager owner, DesktopPlaybackPolicy playback, Action pointerChanged) : IDisposable {
        readonly List<(MountedMonitor Entry, SceneRuntimeInstance Previous, SceneSurface Old)> _replacements = [];
        bool _committed;

        internal void Replace(MountedMonitor entry, SceneRuntimeInstance next) {
            var old = entry.Surface;
            var surface = next.Session.CreateSurface(old.DisplayName);
            _replacements.Add((entry, entry.Instance, old));
            old.PointerPreviewRequirementChanged -= pointerChanged;
            entry.Instance = next;
            entry.Surface = surface;
            playback.Configure(surface, entry.PersistentId, old.DisplayRefreshRateHz);
            surface.SetPaused(old.IsExplicitlyPaused);
            surface.SetAutomaticPause(old.IsAutomaticallyPaused);
            surface.PointerPreviewRequirementChanged += pointerChanged;
            owner.ObserveMount(entry, surface);
            entry.Window.Content = surface;
        }

        internal void Commit() => _committed = true;

        public void Dispose() {
            foreach (var (entry, previous, old) in _replacements) {
                // A window closed during shell recovery already released its current surface.
                if (_committed || !owner.IsCurrent(entry)) {
                    owner.Release(previous, old);
                    continue;
                }
                var next = entry.Instance;
                var replacement = entry.Surface;
                entry.Instance = previous;
                entry.Surface = old;
                old.PointerPreviewRequirementChanged += pointerChanged;
                entry.Window.Content = old;
                owner.Release(next, replacement);
            }
        }
    }
}
