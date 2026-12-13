using System;
using System.Collections.Generic;
using System.Linq;
using Desuwa.Coup;

namespace Desuwa.Services;

internal sealed class DisplayAssignmentStore {
    readonly AppSettings _settings;
    readonly SceneLibrary _library;

    internal sealed record AssignmentSnapshot(
        Dictionary<string, string?> Entries,
        string? ActiveSceneId);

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

    internal AssignmentSnapshot CaptureSnapshot(IEnumerable<string> persistentIds) {
        var entries = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in persistentIds) {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            entries[id] = _settings.WallpaperAssignments.TryGetValue(id, out var value) ? value : null;
        }
        return new AssignmentSnapshot(entries, _settings.ActiveSceneId);
    }

    internal void RestoreSnapshot(AssignmentSnapshot snapshot, bool save = true) {
        foreach (var (id, previous) in snapshot.Entries) {
            if (previous is null)
                _settings.WallpaperAssignments.Remove(id);
            else
                _settings.WallpaperAssignments[id] = previous;
        }
        _settings.ActiveSceneId = snapshot.ActiveSceneId;
        if (save)
            _settings.Save();
    }

    internal void SetAssignments(IEnumerable<(DisplaySlot Slot, string? SceneId, bool IsPrimary)> updates, bool save = true) {
        bool any = false;
        foreach (var (slot, sceneId, isPrimary) in updates) {
            if (slot.Layer != PresentationLayer.Wallpaper || string.IsNullOrWhiteSpace(slot.MonitorPersistentId))
                continue;
            _settings.WallpaperAssignments[slot.MonitorPersistentId] = sceneId ?? string.Empty;
            if (sceneId != null && (isPrimary || !HasPreset(_settings.ActiveSceneId)))
                _settings.ActiveSceneId = sceneId;
            any = true;
        }
        if (any && save)
            _settings.Save();
    }

    internal void ReplaceStoredSceneReferences(string oldSceneId, string? replacementSceneId, bool save = true) {
        bool changed = false;
        var keys = _settings.WallpaperAssignments
            .Where(kv => string.Equals(kv.Value, oldSceneId, StringComparison.Ordinal))
            .Select(kv => kv.Key)
            .ToArray();

        foreach (var key in keys) {
            _settings.WallpaperAssignments[key] = replacementSceneId ?? string.Empty;
            changed = true;
        }

        if (string.Equals(_settings.ActiveSceneId, oldSceneId, StringComparison.Ordinal)) {
            _settings.ActiveSceneId = replacementSceneId
                ?? _library.Presets.FirstOrDefault(p => !string.Equals(p.Id, oldSceneId, StringComparison.Ordinal))?.Id;
            changed = true;
        }

        if (changed && save)
            _settings.Save();
    }

    internal static string? GetPrimaryPersistentId(IReadOnlyList<MonitorInfo> monitors) =>
        monitors.FirstOrDefault(static m => m.IsPrimary)?.PersistentId
        ?? monitors.FirstOrDefault()?.PersistentId;
}
