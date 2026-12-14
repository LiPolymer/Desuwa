using System;
using System.Collections.Generic;
using System.Linq;
using Desuwa.Coup;

namespace Desuwa.Services;

internal sealed class DisplayAssignmentStore {
    readonly AppSettings _settings;
    readonly SceneLibrary _library;

    internal sealed record AssignmentSnapshot(Dictionary<string, string> Entries, string? ActiveSceneId);

    internal DisplayAssignmentStore(AppSettings settings, SceneLibrary library) {
        _settings = settings;
        _library = library;
    }

    internal bool HasPreset(string? sceneId) =>
        !string.IsNullOrWhiteSpace(sceneId) &&
        _library.Presets.Any(p => string.Equals(p.Id, sceneId, StringComparison.Ordinal));

    internal string? ResolveDefaultSceneId(string? primaryPersistentId) {
        if (!string.IsNullOrWhiteSpace(primaryPersistentId) &&
            _settings.WallpaperAssignments.TryGetValue(primaryPersistentId, out var primaryAssigned) &&
            !string.IsNullOrWhiteSpace(primaryAssigned) &&
            HasPreset(primaryAssigned)) {
            return primaryAssigned;
        }

        if (HasPreset(_settings.ActiveSceneId))
            return _settings.ActiveSceneId;

        return _library.Presets.FirstOrDefault()?.Id;
    }

    internal string? ResolveSceneId(DisplaySlot slot, string? primaryPersistentId) {
        if (slot.Layer != PresentationLayer.Wallpaper)
            return null;

        if (!string.IsNullOrWhiteSpace(slot.MonitorPersistentId) &&
            _settings.WallpaperAssignments.TryGetValue(slot.MonitorPersistentId, out var stored)) {
            // Empty string explicitly means "no wallpaper / native desktop".
            if (stored.Length == 0)
                return null;
            if (HasPreset(stored))
                return stored;
        }

        return ResolveDefaultSceneId(primaryPersistentId);
    }

    internal void EnsureKnownAssignments(IReadOnlyList<MonitorInfo> monitors, bool allowPersist) {
        if (monitors.Count == 0)
            return;

        var primaryId = GetPrimaryPersistentId(monitors);
        var defaultScene = ResolveDefaultSceneId(primaryId);
        if (defaultScene == null)
            return;

        bool dirty = false;
        foreach (var monitor in monitors) {
            if (string.IsNullOrWhiteSpace(monitor.PersistentId))
                continue;
            if (!_settings.WallpaperAssignments.ContainsKey(monitor.PersistentId)) {
                _settings.WallpaperAssignments[monitor.PersistentId] = defaultScene;
                dirty = true;
            }
        }

        if (!HasPreset(_settings.ActiveSceneId)) {
            _settings.ActiveSceneId = defaultScene;
            dirty = true;
        }

        if (dirty && allowPersist)
            _settings.Save();
    }

    // Include disconnected displays: deleting a scene also changes their saved references.
    internal AssignmentSnapshot CaptureSnapshot() =>
        new(new(_settings.WallpaperAssignments, StringComparer.OrdinalIgnoreCase), _settings.ActiveSceneId);

    internal void RestoreSnapshot(AssignmentSnapshot snapshot) {
        _settings.WallpaperAssignments = snapshot.Entries;
        _settings.ActiveSceneId = snapshot.ActiveSceneId;
    }

    internal void SetAssignments(IReadOnlyCollection<string> targets, string? sceneId, string? primaryId, string? deleting) {
        foreach (var id in targets) {
            _settings.WallpaperAssignments[id] = sceneId ?? string.Empty;
            if (sceneId != null && (string.Equals(id, primaryId, StringComparison.OrdinalIgnoreCase) || !HasPreset(_settings.ActiveSceneId)))
                _settings.ActiveSceneId = sceneId;
        }
        if (deleting == null)
            return;
        foreach (var (id, assigned) in _settings.WallpaperAssignments) {
            if (assigned == deleting)
                _settings.WallpaperAssignments[id] = sceneId ?? string.Empty;
        }
        if (_settings.ActiveSceneId == deleting)
            _settings.ActiveSceneId = sceneId;
    }

    internal static string PersistentId(MonitorInfo monitor) =>
        string.IsNullOrWhiteSpace(monitor.PersistentId) ? monitor.DeviceName : monitor.PersistentId;

    internal static string? GetPrimaryPersistentId(IReadOnlyList<MonitorInfo> monitors) =>
        monitors.FirstOrDefault(static m => m.IsPrimary)?.PersistentId
        ?? monitors.FirstOrDefault()?.PersistentId;
}
