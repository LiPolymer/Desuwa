using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed class SceneRuntimeInstance : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly Action<string> _onSaved;
    readonly Action _onStateChanged;
    bool _subscribed;
    bool _disposed;

    internal string SceneId { get; }
    internal ScenePersistence Storage { get; }
    internal SceneSession Session { get; }
    internal int SurfaceCount => _surfaces.Count;
    internal bool IsReadOnly => Storage.IsReadOnly;

    internal SceneRuntimeInstance(
        string sceneId,
        ScenePersistence storage,
        SceneSession session,
        Action<string> onSaved,
        Action onStateChanged) {
        SceneId = sceneId;
        Storage = storage;
        Session = session;
        _onSaved = onSaved;
        _onStateChanged = onStateChanged;
    }

    internal void AttachEvents() {
        if (_subscribed)
            return;
        Storage.Saved += HandleSaved;
        Storage.PropertyChanged += HandlePropertyChanged;
        _subscribed = true;
    }

    internal void DetachEvents() {
        if (!_subscribed)
            return;
        Storage.Saved -= HandleSaved;
        Storage.PropertyChanged -= HandlePropertyChanged;
        _subscribed = false;
    }

    internal SceneSurface CreateSurface(string? displayName) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var surface = Session.CreateSurface(displayName);
        _surfaces.Add(surface);
        return surface;
    }

    internal bool RemoveSurface(SceneSurface surface) {
        _surfaces.Remove(surface);
        return _surfaces.Count == 0;
    }

    internal void DisposeSessionOnly() {
        if (_disposed)
            return;
        _disposed = true;
        DetachEvents();
        foreach (var surface in _surfaces.ToArray())
            surface.Dispose();
        _surfaces.Clear();
        Session.Dispose();
    }

    public void Dispose() {
        DisposeSessionOnly();
        Storage.Dispose();
    }

    void HandleSaved() => _onSaved(SceneId);

    void HandlePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(ScenePersistence.Failure) or nameof(ScenePersistence.SaveStatus))
            _onStateChanged();
    }
}

internal sealed class SceneRuntimePool : IDisposable {
    readonly SceneLibrary _library;
    readonly PluginRegistry _registry;
    readonly Action<string> _sceneSaved;
    readonly Action _stateChanged;
    readonly Dictionary<string, SceneRuntimeInstance> _active = new(StringComparer.Ordinal);
    readonly Dictionary<string, PendingStorage> _pendingSaveFailures = new(StringComparer.Ordinal);
    bool _disposed;

    internal SceneRuntimePool(
        SceneLibrary library,
        PluginRegistry registry,
        Action<string> sceneSaved,
        Action stateChanged) {
        _library = library;
        _registry = registry;
        _sceneSaved = sceneSaved;
        _stateChanged = stateChanged;
    }

    internal IReadOnlyCollection<SceneRuntimeInstance> ActiveInstances => _active.Values;

    internal bool TryGet(string sceneId, [NotNullWhen(true)] out SceneRuntimeInstance? instance) =>
        _active.TryGetValue(sceneId, out instance);

    internal ScenePersistence? TryGetStorage(string sceneId) {
        if (_active.TryGetValue(sceneId, out var instance))
            return instance.Storage;
        if (_pendingSaveFailures.TryGetValue(sceneId, out var pending))
            return pending.Storage;
        return null;
    }

    internal SceneRuntimeInstance? Acquire(string sceneId, out string? error) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        error = null;

        if (_active.TryGetValue(sceneId, out var existing))
            return existing;

        ScenePersistence storage;
        if (_pendingSaveFailures.Remove(sceneId, out var pending)) {
            pending.Detach();
            storage = pending.Storage;
        } else {
            if (!TryLoadStorage(sceneId, out var loaded, out error))
                return null;
            storage = loaded;
        }

        var session = new SceneSession(storage.Document, _registry);
        var instance = new SceneRuntimeInstance(sceneId, storage, session, _sceneSaved, _stateChanged);
        instance.AttachEvents();
        _active.Add(sceneId, instance);
        return instance;
    }

    internal bool TryPrepareReload(string sceneId, [NotNullWhen(true)] out SceneRuntimeInstance? replacement, out string? error) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        replacement = null;
        if (!TryLoadStorage(sceneId, out var storage, out error))
            return false;

        var session = new SceneSession(storage.Document, _registry);
        replacement = new SceneRuntimeInstance(sceneId, storage, session, _sceneSaved, _stateChanged);
        return true;
    }

    internal void CommitReload(string sceneId, SceneRuntimeInstance replacement) {
        if (_active.Remove(sceneId, out var previous))
            previous.Dispose();
        if (_pendingSaveFailures.Remove(sceneId, out var pending))
            pending.Dispose();

        replacement.AttachEvents();
        _active[sceneId] = replacement;
        _stateChanged();
    }

    internal bool ReleaseSurface(string sceneId, SceneSurface surface) {
        surface.Dispose();
        if (!_active.TryGetValue(sceneId, out var instance))
            return false;
        if (!instance.RemoveSurface(surface))
            return false;

        Retire(instance);
        return true;
    }

    internal void ReleaseIfUnused(string sceneId) {
        if (_active.TryGetValue(sceneId, out var instance) && instance.SurfaceCount == 0)
            Retire(instance);
    }

    internal void DiscardPending(string sceneId) {
        if (_pendingSaveFailures.Remove(sceneId, out var pending)) {
            pending.Dispose();
            _stateChanged();
        }
    }

    internal bool FlushScene(string sceneId, out string? failure) {
        var storage = TryGetStorage(sceneId);
        if (storage is null) {
            failure = null;
            return true;
        }

        if (storage.Flush()) {
            failure = null;
            return true;
        }

        failure = storage.Failure ?? "当前场景尚未保存。";
        return false;
    }

    internal bool FlushAll() {
        bool allSucceeded = true;
        foreach (var instance in _active.Values.ToArray()) {
            if (!instance.Storage.Flush())
                allSucceeded = false;
        }
        foreach (var pending in _pendingSaveFailures.Values.ToArray()) {
            if (!pending.Storage.Flush())
                allSucceeded = false;
        }
        return allSucceeded;
    }

    internal IReadOnlyList<SceneSaveIssue> GetSaveFailures() {
        List<SceneSaveIssue>? issues = null;
        foreach (var (sceneId, instance) in _active) {
            if (!string.IsNullOrEmpty(instance.Storage.Failure)) {
                issues ??= [];
                issues.Add(new SceneSaveIssue(sceneId, instance.Storage.Failure));
            }
        }
        foreach (var (sceneId, pending) in _pendingSaveFailures) {
            if (!string.IsNullOrEmpty(pending.Storage.Failure)) {
                issues ??= [];
                issues.Add(new SceneSaveIssue(sceneId, pending.Storage.Failure));
            }
        }
        return issues is null ? [] : issues;
    }

    internal IReadOnlyList<string> GetSceneNotices() {
        HashSet<string>? seen = null;
        List<string>? notices = null;
        foreach (var instance in _active.Values) {
            if (string.IsNullOrWhiteSpace(instance.Storage.Notice))
                continue;
            seen ??= new HashSet<string>(StringComparer.Ordinal);
            if (seen.Add(instance.Storage.Notice)) {
                notices ??= [];
                notices.Add(instance.Storage.Notice);
            }
        }
        return notices is null ? [] : notices;
    }

    internal ScenePersistence? PickPrimaryOrFailingStorage(string? preferredSceneId) {
        foreach (var instance in _active.Values) {
            if (!string.IsNullOrEmpty(instance.Storage.Failure))
                return instance.Storage;
        }
        foreach (var pending in _pendingSaveFailures.Values) {
            if (!string.IsNullOrEmpty(pending.Storage.Failure))
                return pending.Storage;
        }
        if (preferredSceneId != null && _active.TryGetValue(preferredSceneId, out var preferred))
            return preferred.Storage;
        return _active.Values.FirstOrDefault()?.Storage;
    }

    void Retire(SceneRuntimeInstance instance) {
        _active.Remove(instance.SceneId);
        bool flushed = instance.Storage.Flush();
        instance.DisposeSessionOnly();

        if (flushed) {
            instance.Storage.Dispose();
        } else {
            // Preserve the single writer until the user retries saving or exits.
            var pending = new PendingStorage(instance.SceneId, instance.Storage, OnPendingSaved, _stateChanged);
            _pendingSaveFailures[instance.SceneId] = pending;
        }

        _stateChanged();
    }

    void OnPendingSaved(string sceneId) {
        if (_pendingSaveFailures.Remove(sceneId, out var pending))
            pending.Dispose();
        _sceneSaved(sceneId);
        _stateChanged();
    }

    bool TryLoadStorage(string sceneId, [NotNullWhen(true)] out ScenePersistence? storage, out string? error) {
        storage = null;
        string path;
        try {
            path = _library.GetScenePath(sceneId);
        } catch (KeyNotFoundException) {
            error = $"找不到壁纸场景：{sceneId}";
            return false;
        }

        try {
            var candidate = new ScenePersistence(path, _registry);
            if (candidate.IsUnavailable) {
                error = candidate.Notice ?? "无法加载壁纸场景。";
                candidate.Dispose();
                return false;
            }
            storage = candidate;
            error = null;
            return true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) {
            error = $"无法加载壁纸场景：{ex.Message}";
            return false;
        }
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var instance in _active.Values.ToArray()) {
            instance.DisposeSessionOnly();
            instance.Storage.Flush();
            instance.Storage.Dispose();
        }
        _active.Clear();
        foreach (var pending in _pendingSaveFailures.Values.ToArray()) {
            pending.Storage.Flush();
            pending.Dispose();
        }
        _pendingSaveFailures.Clear();
    }

    sealed class PendingStorage : IDisposable {
        readonly string _sceneId;
        readonly Action<string> _onSaved;
        readonly Action _onStateChanged;
        bool _attached;

        internal ScenePersistence Storage { get; }

        internal PendingStorage(string sceneId, ScenePersistence storage, Action<string> onSaved, Action onStateChanged) {
            _sceneId = sceneId;
            Storage = storage;
            _onSaved = onSaved;
            _onStateChanged = onStateChanged;
            Storage.Saved += HandleSaved;
            Storage.PropertyChanged += HandlePropertyChanged;
            _attached = true;
        }

        internal void Detach() {
            if (!_attached)
                return;
            Storage.Saved -= HandleSaved;
            Storage.PropertyChanged -= HandlePropertyChanged;
            _attached = false;
        }

        public void Dispose() {
            Detach();
            Storage.Dispose();
        }

        void HandleSaved() => _onSaved(_sceneId);

        void HandlePropertyChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(ScenePersistence.Failure) or nameof(ScenePersistence.SaveStatus))
                _onStateChanged();
        }
    }
}
