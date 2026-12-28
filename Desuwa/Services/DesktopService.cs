using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.Editor;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Models;
using Desuwa.Views;
using Microsoft.Extensions.Logging;
using static Desuwa.Services.DisplayAssignmentStore;

namespace Desuwa.Services;

public sealed partial class DesktopService : ObservableObject, IDisposable {
    const string HotKeyUnavailable = "紧急快捷键不可用，请在壁纸库中停用桌面或从托盘退出。";
    readonly ILogger _log = AppLogging.CreateLogger<DesktopService>();
    readonly Window _main;
    readonly SceneLibrary _library;
    readonly AppSettings _settings;
    readonly DisplayAssignmentStore _assignments;
    readonly SceneRuntimePool _pool;
    readonly Dictionary<string, object> _coverRequests = new(StringComparer.Ordinal);
    readonly ScenePersistence _idleStorage;
    readonly DesktopMountManager _mounts;
    readonly DesktopPlaybackPolicy _playback;
    readonly Dictionary<string, string> _displayErrors = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyDictionary<nint, MountedMonitor> Mounted => _mounts.Entries;
    readonly Screens _screens;
    readonly List<DisplayIdentifierWindow> _identifiers = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    IReadOnlyList<MonitorInfo> _monitors = [];
    AvaloniaDesktopHost? _host;
    EditorSession? _editor;
    string? _editingSceneId;
    List<MonitorInfo>? _editingMonitors;
    PrefabEditSession? _prefabEdit;
    bool _suppressHostStateRefresh;
    bool _disposed;

    sealed class PrefabEditSession(
        string returnSceneId,
        ElementPrefabDocument prefab,
        PrefabLibrary ownerLibrary,
        SceneSession session,
        ScenePersistence storage,
        bool ownsSession,
        List<(MountedMonitor Entry, SceneSurface Original, SceneSurface Preview)> swaps,
        List<(Avalonia.Visual Visual, double Opacity)> dimmedVisuals,
        Action<bool>? setInPlaceEditing) : IDisposable {
        internal string ReturnSceneId => returnSceneId;
        internal ElementPrefabDocument Prefab => prefab;
        internal PrefabLibrary OwnerLibrary => ownerLibrary;
        internal SceneSession Session => session;
        internal ScenePersistence Storage => storage;
        internal bool OwnsSession => ownsSession;

        public void Dispose() {
            setInPlaceEditing?.Invoke(false);
            foreach (var (visual, opacity) in dimmedVisuals)
                visual.Opacity = opacity;
            dimmedVisuals.Clear();
            foreach (var (entry, original, preview) in swaps) {
                if (ReferenceEquals(entry.Window.Content, preview))
                    entry.Window.Content = original;
                preview.Dispose();
            }
            swaps.Clear();
            if (ownsSession)
                session.Dispose();
            else
                session.SetEditing(false);
            storage.Dispose();
        }
    }

    [ObservableProperty] public partial ScenePersistence Storage { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DisplayInfo> Displays { get; private set; } = [];
    [ObservableProperty] public partial bool IsEnabled { get; private set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial bool IsPanicHotKeyRegistered { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "未启用";
    [ObservableProperty] public partial string? Notice { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSaveFailures))]
    public partial IReadOnlyList<SceneSaveIssue> SaveFailures { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> SceneNotices { get; private set; } = [];

    public bool HasSaveFailures => SaveFailures.Count > 0;
    public string? ActiveSceneId { get; private set; }
    public event Action? ActiveSceneChanged;
    public event Action<string>? SceneSaved;

    public WallpaperPausePolicy PausePolicy {
        get => _playback.PausePolicy;
        set {
            if (_playback.PausePolicy == value)
                return;
            _playback.PausePolicy = value;
            UpdatePauseEvaluation();
        }
    }

    public int TargetFps {
        get => _playback.TargetFps;
        set {
            var normalized = FrameRateLimits.Normalize(value);
            if (_playback.TargetFps == normalized)
                return;
            _playback.TargetFps = normalized;
            _playback.RefreshPacing(_monitors);
            RefreshDisplays();
        }
    }

    internal DesktopService(Window main, SceneLibrary library, IServiceProvider appServices, AppSettings settings) {
        _main = main;
        _library = library;
        _settings = settings;
        _screens = main.Screens;

        _assignments = new DisplayAssignmentStore(settings, library);
        _pool = new SceneRuntimePool(library, appServices, OnPoolSceneSaved, OnPoolStateChanged);
        _mounts = new DesktopMountManager(_pool, UpdatePointerObserver, OnWindowClosing, OnWindowClosed, ScheduleCover);
        _playback = new DesktopPlaybackPolicy(settings, Mounted, OnPausedChanged);
        _idleStorage = new ScenePersistence(null, library.Registry);
        Storage = _idleStorage;

        _screens.Changed += OnScreensChanged;
        _timer.Tick += (_, _) => CloseIdentifiers();

        RefreshTopologySnapshot();
        _assignments.EnsureKnownAssignments(_monitors, allowPersist: library.RecoveryNotice == null);
        RefreshRuntimeState(notifyActiveChanged: false);
    }

    internal DesktopSampler CreateSampler() => new(Mounted, _playback, _library);

    internal void ScheduleCover(string sceneId) {
        if (_disposed || !Mounted.Values.Any(entry => entry.SceneId == sceneId)) return;
        var request = _coverRequests[sceneId] = new object();
        _ = CaptureAsync();

        async System.Threading.Tasks.Task CaptureAsync() {
            // Coalesce mirrored mounts and parameter scrubbing. Never capture a detached or swapped scene.
            await System.Threading.Tasks.Task.Delay(400);
            if (_coverRequests.GetValueOrDefault(sceneId) != request) return;
            try {
                if (_disposed || _editingSceneId == sceneId) return;
                var entry = Mounted.Values.FirstOrDefault(m => m.SceneId == sceneId && !m.Instance.IsReadOnly && m.Surface.IsPresenting)
                    ?? Mounted.Values.FirstOrDefault(m => m.SceneId == sceneId && !m.Instance.IsReadOnly);
                if (entry == null) return;
                var surface = entry.Surface;
                await _library.Covers.CaptureWhenReadyAsync(sceneId, surface, () =>
                    !_disposed && _editingSceneId != sceneId && entry.Surface == surface &&
                    _coverRequests.GetValueOrDefault(sceneId) == request && entry.Instance.Storage.Failure == null);
            } finally {
                if (_coverRequests.GetValueOrDefault(sceneId) == request) _coverRequests.Remove(sceneId);
            }
        }
    }

    public IReadOnlyList<DisplayInfo> GetDisplaysForScene(string sceneId) {
        if (string.IsNullOrWhiteSpace(sceneId))
            return [];
        return Displays.Where(d => string.Equals(d.AssignedSceneId, sceneId, StringComparison.Ordinal)).ToArray();
    }

    public bool IsSceneAssigned(string sceneId) =>
        !string.IsNullOrWhiteSpace(sceneId) &&
        Displays.Any(d => string.Equals(d.AssignedSceneId, sceneId, StringComparison.Ordinal));

    public bool IsSceneRunning(string sceneId) =>
        IsEnabled && !string.IsNullOrWhiteSpace(sceneId) &&
        Mounted.Values.Any(m => string.Equals(m.SceneId, sceneId, StringComparison.Ordinal));

    public bool CanEditScene(string sceneId) {
        if (_editor != null || _host is not { IsRecovering: false, CurrentMode: not CoupMode.Detached })
            return false;
        if (string.IsNullOrWhiteSpace(sceneId) || !_pool.TryGet(sceneId, out var instance) || instance.IsReadOnly)
            return false;
        return Mounted.Values.Any(m => string.Equals(m.SceneId, sceneId, StringComparison.Ordinal));
    }

    public IReadOnlyList<string> GetRunningSceneIds() {
        if (!IsEnabled || Mounted.Count == 0)
            return [];

        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var display in Displays.OrderByDescending(static d => d.IsPrimary).ThenBy(static d => d.Number)) {
            if (display.MonitorId != 0 &&
                Mounted.TryGetValue(display.MonitorId, out var entry) &&
                seen.Add(entry.SceneId)) {
                ordered.Add(entry.SceneId);
            }
        }

        foreach (var entry in Mounted.Values) {
            if (seen.Add(entry.SceneId))
                ordered.Add(entry.SceneId);
        }

        return ordered;
    }

    public IReadOnlyList<string> GetEditableSceneIds() {
        if (_editor != null || _host is not { IsRecovering: false, CurrentMode: not CoupMode.Detached })
            return [];

        var result = new List<string>();
        foreach (var sceneId in GetRunningSceneIds()) {
            if (_pool.TryGet(sceneId, out var instance) && !instance.IsReadOnly)
                result.Add(sceneId);
        }
        return result;
    }

    internal ScenePersistence? GetActiveStorage(string sceneId) =>
        string.IsNullOrWhiteSpace(sceneId) ? null : _pool.TryGetStorage(sceneId);

    internal bool FlushScene(string sceneId, out string? failure) {
        if (string.IsNullOrWhiteSpace(sceneId)) {
            failure = null;
            return true;
        }
        bool flushed = _pool.FlushScene(sceneId, out failure);
        RefreshPersistenceState();
        return flushed;
    }

    internal bool FlushAll() {
        bool flushed = _pool.FlushAll();
        RefreshPersistenceState();
        return flushed;
    }

    internal void SetVariableOverride(string sceneId, Guid variableId, ParameterValue value) =>
        _pool.SetVariableOverride(sceneId, variableId, value);

    internal void RemoveVariableOverride(string sceneId, Guid variableId) =>
        _pool.RemoveVariableOverride(sceneId, variableId);

    internal void ClearVariableOverrides(string sceneId) =>
        _pool.ClearVariableOverrides(sceneId);

    public bool RetrySave(string sceneId) {
        bool flushed = FlushScene(sceneId, out _);
        RefreshDisplays();
        return flushed;
    }

    public bool RetryAllSaves() {
        bool flushed = FlushAll();
        RefreshDisplays();
        return flushed;
    }

    public int? GetDisplayTargetFpsOverride(string persistentId) =>
        string.IsNullOrWhiteSpace(persistentId) ? null : _playback.GetOverride(persistentId.Trim());

    public void SetDisplayTargetFps(string persistentId, int? fpsOverride) {
        if (string.IsNullOrWhiteSpace(persistentId) || !_playback.SetOverride(persistentId.Trim(), fpsOverride))
            return;
        _playback.RefreshPacing(_monitors);
        RefreshDisplays();
    }

    public bool AssignDisplay(string persistentId, string? sceneId, bool enable = false) =>
        AssignDisplays([persistentId], sceneId, enable);

    public bool AssignDisplays(IReadOnlyList<string> persistentIds, string? sceneId, bool enable = true) {
        ArgumentNullException.ThrowIfNull(persistentIds);

        var targets = new List<string>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in persistentIds) {
            if (!string.IsNullOrWhiteSpace(id) && seenTargets.Add(id.Trim()))
                targets.Add(id.Trim());
        }
        if (targets.Count == 0)
            return false;
        if (_host == null)
            RefreshTopologySnapshot();
        return ApplyAssignments(targets, sceneId, enable);
    }

    internal bool DeleteScene(string sceneId, string fallbackId) {
        if (!_assignments.HasPreset(sceneId) || fallbackId == sceneId)
            return false;
        // A disconnected scene can still own unsaved edits in the pool.
        if (_editingSceneId == sceneId)
            FinishEditing();
        if (!FlushScene(sceneId, out var failure)) {
            Notice = failure;
            return false;
        }
        if (_host == null)
            RefreshTopologySnapshot();
        var primary = GetPrimaryPersistentId(_monitors);
        var targets = _monitors.Select(PersistentId)
            .Where(id => _assignments.ResolveSceneId(DisplaySlot.Wallpaper(id), primary) == sceneId)
            .ToList();
        return ApplyAssignments(targets, fallbackId, enable: false, deleting: sceneId);
    }

    bool ApplyAssignments(List<string> targets, string? sceneId, bool enable, string? deleting = null) {
        _assignments.EnsureKnownAssignments(_monitors, allowPersist: _library.RecoveryNotice == null);

        if (sceneId != null && !_assignments.HasPreset(sceneId)) {
            Notice = $"找不到壁纸场景：{sceneId}";
            return false;
        }

        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(_monitors);
        var monitorByPersistent = _monitors
            .Where(static m => !string.IsNullOrWhiteSpace(m.PersistentId))
            .GroupBy(static m => m.PersistentId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (enable && targets.Any(id => !monitorByPersistent.ContainsKey(id))) {
            Notice = "目标显示器已断开，请重新选择显示器。";
            return false;
        }
        if (deleting == null && (!enable || IsEnabled) &&
            targets.All(id => _assignments.ResolveSceneId(DisplaySlot.Wallpaper(id), primaryId) == sceneId &&
                !_displayErrors.ContainsKey(id) && (!IsEnabled || !monitorByPersistent.TryGetValue(id, out var monitor) ||
                Mounted.GetValueOrDefault(monitor.MonitorId)?.SceneId == sceneId)))
            return true;

        if (_editingSceneId != null && IsEditingAffectedByTargets(targets, sceneId, monitorByPersistent))
            FinishEditing();
        if (!EnsureRetiringScenesFlushed(targets, sceneId, monitorByPersistent))
            return false;

        var snapshot = _assignments.CaptureSnapshot();
        var previousErrors = new Dictionary<string, string>(_displayErrors, StringComparer.OrdinalIgnoreCase);
        bool startHost = enable && !IsEnabled;
        bool persisted = false;
        bool committed = false;
        var synced = new List<nint>();
        _suppressHostStateRefresh = true;
        try {
            using var swap = _mounts.BeginSwap(_playback);
            _assignments.SetAssignments(targets, sceneId, primaryId, deleting);
            foreach (var id in targets)
                _displayErrors.Remove(id);

            if (startHost)
                Enable();
            else if (IsEnabled && _host is { } host) {
                SceneRuntimeInstance? next = null;
                foreach (var id in targets) {
                    if (!monitorByPersistent.TryGetValue(id, out var monitor))
                        continue;
                    if (sceneId != null && Mounted.TryGetValue(monitor.MonitorId, out var entry)) {
                        if (entry.SceneId == sceneId)
                            continue;
                        next ??= _pool.Acquire(sceneId, out var error) ?? throw new IOException(error);
                        swap.Replace(entry, next);
                    } else {
                        synced.Add(monitor.MonitorId);
                        host.SyncMonitor(monitor.MonitorId);
                        if (host.CurrentMode == CoupMode.Detached)
                            throw new IOException(Notice ?? "桌面宿主已断开。");
                    }
                }
            }

            if (enable || IsEnabled)
                RequireMountedTargets(targets, sceneId, monitorByPersistent);

            _settings.SaveChecked();
            persisted = true;
            if (deleting != null && !_library.Delete(deleting))
                throw new IOException("无法从壁纸库中删除该场景。");
            swap.Commit();
            committed = true;
            Notice = IsEnabled && !IsPanicHotKeyRegistered ? HotKeyUnavailable : null;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception) {
            Notice = $"{(deleting == null ? "应用" : "删除")}壁纸失败：{ex.Message}";
        } finally {
            try {
                if (!committed) {
                    _assignments.RestoreSnapshot(snapshot);
                    _displayErrors.Clear();
                    foreach (var (id, error) in previousErrors)
                        _displayErrors[id] = error;
                    if (startHost) {
                        var failure = Notice;
                        Disable();
                        Notice = failure;
                    } else if (_host is { CurrentMode: not CoupMode.Detached } live) {
                        foreach (var monitorId in synced)
                            live.SyncMonitor(monitorId);
                    }
                    if (sceneId != null)
                        _pool.ReleaseIfUnused(sceneId);
                    if (persisted)
                        _settings.SaveChecked();
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) {
                Notice += $" 恢复原分配失败：{ex.Message}";
            } finally {
                _suppressHostStateRefresh = false;
                UpdatePointerObserver();
                UpdatePauseEvaluation();
                RefreshRuntimeState(notifyActiveChanged: committed);
            }
        }
        return committed;
    }

    void RequireMountedTargets(List<string> targets, string? sceneId, Dictionary<string, MonitorInfo> monitors) {
        if (_host is not { CurrentMode: not CoupMode.Detached, IsRecovering: false } host)
            throw new IOException(Notice ?? "桌面宿主未就绪。");
        foreach (var id in targets) {
            if (!monitors.TryGetValue(id, out var monitor))
                continue;
            var entry = Mounted.GetValueOrDefault(monitor.MonitorId);
            if (entry?.SceneId != sceneId || (entry != null &&
                (!StringComparer.OrdinalIgnoreCase.Equals(entry.PersistentId, id) ||
                 !host.AttachResults.TryGetValue(monitor.MonitorId, out var result) || !result.Succeeded)))
                throw new IOException(_displayErrors.GetValueOrDefault(id) ?? $"未能更新显示器 {monitor.FriendlyName} 的壁纸。");
        }
    }

    internal bool SwitchScene(string sceneId, bool enable, bool reload = false) {
        if (reload)
            return ReloadScene(sceneId);

        if (_host == null)
            RefreshTopologySnapshot();

        if (_monitors.Count == 0) {
            if (!_assignments.HasPreset(sceneId)) {
                Notice = $"找不到壁纸场景：{sceneId}";
                return false;
            }
            _settings.ActiveSceneId = sceneId;
            _settings.Save();
            RefreshRuntimeState(notifyActiveChanged: true);
            if (enable && !IsEnabled)
                Enable();
            return !enable || IsEnabled;
        }

        var allIds = _monitors.Select(static m => m.PersistentId).Where(static id => !string.IsNullOrWhiteSpace(id)).ToArray();
        return AssignDisplays(allIds, sceneId, enable);
    }

    internal bool ReloadScene(string sceneId) {
        if (string.IsNullOrWhiteSpace(sceneId))
            return false;

        if (!_pool.TryGet(sceneId, out _))
            return true;

        if (string.Equals(_editingSceneId, sceneId, StringComparison.Ordinal))
            FinishEditing();

        if (!_pool.FlushScene(sceneId, out var failure)) {
            Notice = failure ?? "当前场景尚未保存，请先解决保存问题后再重新加载壁纸。";
            RefreshPersistenceState();
            return false;
        }

        if (!_pool.TryPrepareReload(sceneId, out var nextInstance, out var loadError)) {
            Notice = loadError ?? "无法重新加载壁纸。";
            return false;
        }

        bool committed = false;
        _suppressHostStateRefresh = true;
        try {
            using var swap = _mounts.BeginSwap(_playback);
            foreach (var entry in Mounted.Values) {
                if (entry.SceneId == sceneId)
                    swap.Replace(entry, nextInstance);
            }
            _pool.CommitReload(sceneId, nextInstance);
            swap.Commit();
            committed = true;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            Notice = $"无法重新加载壁纸：{ex.Message}";
        } finally {
            if (!committed)
                nextInstance.Dispose();
            _suppressHostStateRefresh = false;
            UpdatePointerObserver();
            UpdatePauseEvaluation();
            RefreshRuntimeState(notifyActiveChanged: committed);
        }
        return committed;
    }

    public void Enable() {
        FinishEditing();
        var target = _settings.DesktopMode switch {
            DesktopMode.Wallpaper => CoupMode.WallpaperUnderlay,
            DesktopMode.Coup => CoupMode.ProgmanTakeover,
            _ => throw new InvalidOperationException($"未知桌面模式：{_settings.DesktopMode}")
        };

        _displayErrors.Clear();
        _log.LogInformation("Enabling desktop wallpaper (mode={Mode}).", target);
        try {
            if (_host is null) {
                _host = new AvaloniaDesktopHost(CreateDesktopWindow) { ShowDetachedWindows = false };
                _host.MonitorsUpdated += OnMonitorsUpdated;
                _host.StateChanged += OnHostStateChanged;
                _host.UnderlayPointerObserved += OnUnderlayPointer;
                _host.Start(target);
            } else {
                ClearPointerPreview(sceneId: null);
                _host.SwitchMode(target);
            }
        } catch (Win32Exception ex) {
            _log.LogError(ex, "Failed to enable desktop wallpaper (mode={Mode}).", target);
            Disable();
            Notice = $"无法启用桌面：{ex.Message}";
        }
    }

    public void Disable() {
        FinishEditing();
        CanEdit = false;
        IsEnabled = false;
        IsPanicHotKeyRegistered = false;
        _playback.Stop();
        _displayErrors.Clear();
        if (_host is { } host) {
            _log.LogInformation("Disabling desktop wallpaper.");
            _host = null;
            host.MonitorsUpdated -= OnMonitorsUpdated;
            host.StateChanged -= OnHostStateChanged;
            host.UnderlayPointerObserved -= OnUnderlayPointer;
            bool previousSuppress = _suppressHostStateRefresh;
            _suppressHostStateRefresh = true;
            try {
                host.Dispose();
            } finally {
                _suppressHostStateRefresh = previousSuppress;
            }
        }
        Status = "已停用";
        Notice = null;
        RefreshTopologySnapshot();
        RefreshRuntimeState(notifyActiveChanged: true);
    }

    public bool EditScene(string sceneId) {
        if (_editor is not null || _host is not { IsRecovering: false, CurrentMode: not CoupMode.Detached } host)
            return false;
        if (string.IsNullOrWhiteSpace(sceneId) || !_pool.TryGet(sceneId, out var instance) || instance.IsReadOnly)
            return false;

        var targets = new List<(MonitorInfo Monitor, DesktopWindow Desktop)>();
        foreach (var monitor in host.Monitors) {
            if (Mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                string.Equals(entry.SceneId, sceneId, StringComparison.Ordinal)) {
                targets.Add((monitor, entry.Window));
            }
        }

        if (targets.Count == 0)
            return false;

        CloseIdentifiers();
        try {
            _editingSceneId = sceneId;
            _editingMonitors = targets.Select(static t => t.Monitor).ToList();
            var overrides = new EditorOverrideController(
                id => _pool.RemoveVariableOverride(sceneId, id),
                () => _pool.PruneVariableOverrides(sceneId, ParameterCatalog.Resolve(instance.Session.Document, instance.Session.Registry)));
            _editor = new EditorSession(
                instance.Session,
                instance.Storage,
                FinishEditing,
                overrides,
                sceneId: sceneId,
                scenes: _library,
                openPrefabEditor: (prefabId, elementId) => Dispatcher.UIThread.Post(() => EditPrefab(sceneId, prefabId, elementId)));
            UpdatePauseEvaluation();
            UpdatePointerObserver();
            ClearPointerPreview(sceneId);
            var error = _editor.Open(_main, host, targets);
            if (error is not null) {
                CloseEditorInternal(saveAndTouch: false);
                Notice = $"无法编辑桌面：{error}";
                return false;
            }
            RefreshDisplays();
            return true;
        } catch (Win32Exception ex) {
            CloseEditorInternal(saveAndTouch: false);
            if (!_main.IsVisible)
                _main.Show();
            Notice = $"无法编辑桌面：{ex.Message}";
            return false;
        }
    }

    public bool EditDisplay(string persistentId) {
        if (string.IsNullOrWhiteSpace(persistentId))
            return false;
        foreach (var entry in Mounted.Values) {
            if (string.Equals(entry.PersistentId, persistentId, StringComparison.OrdinalIgnoreCase))
                return EditScene(entry.SceneId);
        }
        return false;
    }

    internal void EditPrefab(string returnSceneId, Guid prefabId, Guid? targetElementId = null) {
        if (_host is not { IsRecovering: false, CurrentMode: not CoupMode.Detached } host)
            return;
        if (!_pool.TryGet(returnSceneId, out var instance))
            return;
        var scoped = instance.Session.Services.Get<ScopedAssetServices>();
        var ownerLibrary = scoped?.OwnerLibraryOf(prefabId);
        var prefab = ownerLibrary?.Load(prefabId) as ElementPrefabDocument;
        if (scoped == null || ownerLibrary == null || prefab == null) {
            Notice = "找不到要编辑的预置。";
            return;
        }

        // Save and tear down the parent scene editor without popping the main window.
        if (!CloseEditorInternal(saveAndTouch: true))
            return;

        var targets = new List<(MonitorInfo Monitor, DesktopWindow Desktop)>();
        var swaps = new List<(MountedMonitor Entry, SceneSurface Original, SceneSurface Preview)>();
        var dimmed = new List<(Avalonia.Visual Visual, double Opacity)>();

        // Prefer true in-place editing directly on a live mounted PrefabElement instance.
        MountedMonitor? inPlaceEntry = null;
        MonitorInfo? inPlaceMonitor = null;
        SceneSession? subSession = null;
        SceneSurface? subSurface = null;
        Action<bool>? setInPlace = null;

        Guid? resolveElementId = targetElementId;
        if (resolveElementId == null) {
            resolveElementId = FindFirstPrefabElementId(instance.Session.Document.Root, prefabId);
        }
        if (resolveElementId is { } elId) {
            foreach (var monitor in host.Monitors) {
                if (Mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                    string.Equals(entry.SceneId, returnSceneId, StringComparison.Ordinal) &&
                    entry.Surface.TryGetPrefabTarget(elId, out subSession, out subSurface, out setInPlace)) {
                    inPlaceEntry = entry;
                    inPlaceMonitor = monitor;
                    break;
                }
            }
        }

        var returnName = _library.Presets.FirstOrDefault(p => p.Id == returnSceneId)?.Name ?? "主场景";
        var prefabStorage = new ScenePersistence(null, _library.Registry);

        if (inPlaceEntry != null && inPlaceMonitor != null && subSession != null && subSurface != null) {
            try {
                var targetElementGuid = resolveElementId!.Value;
                var mainSurface = inPlaceEntry.Surface;
                void SetDimmed(bool dim) {
                    if (dim) {
                        if (dimmed.Count == 0)
                            DimSiblingsOutsideTarget(mainSurface, targetElementGuid, dimmed);
                    } else {
                        foreach (var (visual, opacity) in dimmed)
                            visual.Opacity = opacity;
                        dimmed.Clear();
                    }
                }
                setInPlace?.Invoke(true);
                subSession.SetEditing(true);
                targets.Add((inPlaceMonitor, inPlaceEntry.Window));

                var prefabContext = new EditorPrefabContext(
                    $"{returnName}  ›  {prefab.Name}",
                    () => ownerLibrary.Save(prefab with { Content = subSession.Document }),
                    InPlaceSurface: subSurface,
                    InPlaceCoordinateRoot: mainSurface,
                    SetBackgroundDimmed: SetDimmed);

                _prefabEdit = new PrefabEditSession(returnSceneId, prefab, ownerLibrary, subSession, prefabStorage,
                    ownsSession: false, swaps, dimmed, setInPlace);
                _editingSceneId = returnSceneId;
                _editingMonitors = [inPlaceMonitor];
                _editor = new EditorSession(subSession, prefabStorage, FinishPrefabEditing, prefabContext: prefabContext);
                UpdatePauseEvaluation();
                UpdatePointerObserver();
                ClearPointerPreview(returnSceneId);
                var error = _editor.Open(_main, host, targets);
                if (error != null) {
                    DiscardPrefabEditing();
                    Notice = $"无法就地编辑预置：{error}";
                    return;
                }
                RefreshDisplays();
                return;
            } catch (Exception ex) {
                DiscardPrefabEditing();
                Notice = $"无法就地编辑预置：{ex.Message}";
                return;
            }
        }

        // Fallback when editing an unplaced prefab directly from the asset browser.
        var prefabSession = new SceneSession(prefab.Content, _library.Registry, sharedServices: scoped);
        try {
            foreach (var monitor in host.Monitors) {
                if (Mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                    string.Equals(entry.SceneId, returnSceneId, StringComparison.Ordinal)) {
                    var previewSurface = prefabSession.CreateSurface(monitor.DeviceName);
                    swaps.Add((entry, entry.Surface, previewSurface));
                    entry.Window.Content = previewSurface;
                    targets.Add((monitor, entry.Window));
                }
            }
            if (targets.Count == 0) {
                prefabSession.Dispose();
                prefabStorage.Dispose();
                return;
            }

            var prefabContext = new EditorPrefabContext(
                $"{returnName}  ›  {prefab.Name}",
                () => ownerLibrary.Save(prefab with { Content = prefabSession.Document }));

            _prefabEdit = new PrefabEditSession(returnSceneId, prefab, ownerLibrary, prefabSession, prefabStorage,
                ownsSession: true, swaps, dimmed, null);
            _editingSceneId = returnSceneId;
            _editingMonitors = targets.Select(static t => t.Monitor).ToList();
            _editor = new EditorSession(prefabSession, prefabStorage, FinishPrefabEditing, prefabContext: prefabContext);
            UpdatePauseEvaluation();
            UpdatePointerObserver();
            ClearPointerPreview(returnSceneId);
            var error = _editor.Open(_main, host, targets);
            if (error != null) {
                DiscardPrefabEditing();
                Notice = $"无法编辑预置：{error}";
                return;
            }
            RefreshDisplays();
        } catch (Exception ex) {
            DiscardPrefabEditing();
            Notice = $"无法编辑预置：{ex.Message}";
        }
    }

    static Guid? FindFirstPrefabElementId(Desuwa.Framework.Elements.Element element, Guid prefabId) {
        if (element is PrefabElement pe && pe.PrefabId == prefabId)
            return pe.Id;
        if (element is Desuwa.Framework.Elements.IContainer container) {
            foreach (var child in container.Children) {
                if (FindFirstPrefabElementId(child, prefabId) is { } found)
                    return found;
            }
        }
        return null;
    }

    static void DimSiblingsOutsideTarget(SceneSurface surface, Guid targetId, List<(Avalonia.Visual Visual, double Opacity)> dimmed) {
        var targetHost = surface.FindHost(targetId);
        if (targetHost == null)
            return;
        var keep = new HashSet<ElementHost>(ReferenceEqualityComparer.Instance);
        for (var ctx = targetHost.Context; ctx != null; ctx = ctx.Parent)
            keep.Add(ctx.Host);
        foreach (var host in surface.Hosts) {
            if (keep.Contains(host))
                continue;
            // Only dim direct siblings along the ancestor chain so opacity doesn't compound multiplicatively.
            if (host.Context.Parent != null && keep.Contains(host.Context.Parent.Host)) {
                dimmed.Add((host, host.Opacity));
                host.Opacity = 0.28;
            }
        }
    }

    bool TryCommitPrefab(PrefabEditSession edit) {
        try {
            edit.OwnerLibrary.Save(edit.Prefab with { Content = edit.Session.Document });
            Notice = null;
            return true;
        } catch (Exception ex) {
            Notice = $"保存预置失败：{ex.Message}";
            return false;
        }
    }

    void DiscardPrefabEditing() {
        var edit = _prefabEdit;
        _prefabEdit = null;
        CloseEditorInternal(saveAndTouch: false);
        edit?.Dispose();
    }

    void FinishPrefabEditing() {
        var edit = _prefabEdit;
        if (edit == null) {
            FinishEditing();
            return;
        }
        if (!TryCommitPrefab(edit))
            return;
        _prefabEdit = null;
        CloseEditorInternal(saveAndTouch: false);
        edit.Dispose();
        if (!_disposed && !EditScene(edit.ReturnSceneId))
            ShowMainWindow();
    }

    internal void EditDesktop() {
        var editable = GetEditableSceneIds().FirstOrDefault();
        if (editable != null)
            EditScene(editable);
    }

    internal bool CloseEditor() => CloseEditorInternal(saveAndTouch: true);

    internal void DiscardEditor() => CloseEditorInternal(saveAndTouch: false);

    bool CloseEditorInternal(bool saveAndTouch) {
        if (_editor is not { } editor) {
            if (saveAndTouch) {
                _pool.FlushAll();
                RefreshPersistenceState();
            }
            return true;
        }

        if (saveAndTouch && _prefabEdit is { } pendingPrefab && !TryCommitPrefab(pendingPrefab))
            return false;

        var editedSceneId = _editingSceneId;
        _editor = null;
        _editingSceneId = null;
        _editingMonitors = null;
        editor.Dispose();
        if (_prefabEdit is { } activePrefabEdit) {
            _prefabEdit = null;
            activePrefabEdit.Dispose();
        }
        UpdatePointerObserver();
        UpdatePauseEvaluation();

        if (saveAndTouch && editedSceneId != null) {
            _pool.TryGetStorage(editedSceneId)?.Save();
            ScheduleCover(editedSceneId);
            try {
                if (_assignments.HasPreset(editedSceneId))
                    _library.Touch(editedSceneId);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Notice = $"无法更新壁纸库时间：{ex.Message}";
            }
        }

        RefreshRuntimeState(notifyActiveChanged: false);
        return true;
    }

    void FinishEditing() {
        if (_editor is not null)
            ShowMainWindow();
    }

    internal void RevealMainWindow() {
        if (!_main.IsVisible)
            _main.Show();
        if (_main.WindowState == WindowState.Minimized)
            _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    internal void ShowMainWindow() {
        if (!CloseEditor())
            return;
        RevealMainWindow();
    }

    public void IdentifyDisplays() {
        _timer.Stop();
        if (_identifiers.Count == 0) {
            if (_host == null) {
                RefreshTopologySnapshot();
                RefreshDisplays();
            }

            for (int i = 0; i < Displays.Count && i < _monitors.Count; i++) {
                var window = new DisplayIdentifierWindow { DataContext = Displays[i] };
                _identifiers.Add(window);
                window.ShowOn(_monitors[i].WorkAreaBounds, _monitors[i].DpiScale);
            }
        }
        _timer.Start();
    }

    void CloseIdentifiers() {
        _timer.Stop();
        foreach (var window in _identifiers) {
            if (window.IsVisible)
                window.Close();
        }
        _identifiers.Clear();
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        CloseEditor();
        _screens.Changed -= OnScreensChanged;
        CloseIdentifiers();
        Disable();
        _pool.Dispose();
        _idleStorage.Dispose();
    }

    bool IsEditingAffectedByTargets(
        List<string> targets,
        string? nextSceneId,
        Dictionary<string, MonitorInfo> monitorByPersistent) {
        if (_editingSceneId == null)
            return false;
        if (string.Equals(nextSceneId, _editingSceneId, StringComparison.Ordinal))
            return true;

        foreach (var id in targets) {
            if (monitorByPersistent.TryGetValue(id, out var monitor) &&
                Mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }

    bool EnsureRetiringScenesFlushed(
        List<string> targets,
        string? nextSceneId,
        Dictionary<string, MonitorInfo> monitorByPersistent) {
        if (Mounted.Count == 0)
            return true;

        var targetMonitorIds = new HashSet<nint>();
        foreach (var id in targets) {
            if (monitorByPersistent.TryGetValue(id, out var monitor))
                targetMonitorIds.Add(monitor.MonitorId);
        }

        var remainingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var impactedScenes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (monitorId, entry) in Mounted) {
            bool switchingAway = targetMonitorIds.Contains(monitorId) &&
                !string.Equals(entry.SceneId, nextSceneId, StringComparison.Ordinal);
            if (switchingAway) {
                impactedScenes.Add(entry.SceneId);
            } else {
                remainingCounts[entry.SceneId] = remainingCounts.GetValueOrDefault(entry.SceneId) + 1;
            }
        }

        foreach (var sceneId in impactedScenes) {
            if (remainingCounts.GetValueOrDefault(sceneId) == 0 && !_pool.FlushScene(sceneId, out var failure)) {
                Notice = failure ?? "当前场景尚未保存，请先解决保存问题后再切换壁纸。";
                RefreshPersistenceState();
                return false;
            }
        }

        return true;
    }

    DesktopWindow? CreateDesktopWindow(MonitorInfo monitor, CoupMode mode) {
        var monitors = _host is { Monitors.Count: > 0 } host ? host.Monitors : _monitors;
        _monitors = monitors;
        _assignments.EnsureKnownAssignments(monitors, allowPersist: !_suppressHostStateRefresh && _library.RecoveryNotice == null);

        var persistentId = PersistentId(monitor);
        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(monitors);
        var sceneId = _assignments.ResolveSceneId(DisplaySlot.Wallpaper(persistentId), primaryId);
        _displayErrors.Remove(persistentId);

        if (sceneId is null)
            return null;

        var window = _mounts.Create(monitor, sceneId, _playback, out var error);
        if (window == null)
            _displayErrors[persistentId] = error ?? "无法加载壁纸场景。";
        return window;
    }

    void OnWindowClosing(string sceneId) {
        if (_editingSceneId == sceneId)
            FinishEditing();
    }

    void OnWindowClosed(string sceneId, Action releaseSurface) {
        if (_editingSceneId == sceneId && _editor is { } editor) {
            // Explorer can destroy the HWND without a Closing event. Finish
            // outside WM_DESTROY, but let the editor commit before retiring its scene.
            Dispatcher.UIThread.Post(() => {
                try {
                    if (ReferenceEquals(_editor, editor))
                        FinishEditing();
                } finally {
                    CompleteWindowClose(releaseSurface);
                }
            });
        } else {
            CompleteWindowClose(releaseSurface);
        }
    }

    void CompleteWindowClose(Action releaseSurface) {
        releaseSurface();
        if (!_suppressHostStateRefresh && !_disposed)
            RefreshRuntimeState(notifyActiveChanged: false);
    }

    void ClearPointerPreview(string? sceneId) {
        foreach (var entry in Mounted.Values) {
            if (sceneId == null || string.Equals(entry.SceneId, sceneId, StringComparison.Ordinal))
                entry.Surface.PreviewPointer(null);
        }
    }

    void UpdatePointerObserver() {
        if (_host is { } host) {
            host.EnableUnderlayPointerObserver = Mounted.Values.Any(entry =>
                !string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal) &&
                entry.Surface.NeedsPointerPreview);
        }
    }

    void OnUnderlayPointer(object? sender, UnderlayPointerSample sample) {
        if (_host is not { } host)
            return;
        if (sample.HasExited) {
            ClearPointerPreview(sceneId: null);
            return;
        }

        var point = sample.ScreenPosition;
        foreach (var monitor in host.Monitors) {
            if (!Mounted.TryGetValue(monitor.MonitorId, out var entry) ||
                string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal) ||
                !entry.Surface.NeedsPointerPreview) {
                continue;
            }

            var bounds = monitor.MonitorBounds;
            entry.Surface.PreviewPointer(new Avalonia.Point(
                (point.X - bounds.Left) / entry.Window.RenderScaling,
                (point.Y - bounds.Top) / entry.Window.RenderScaling));
        }
    }

    void OnMonitorsUpdated(object? sender, EventArgs e) {
        CloseIdentifiers();
        if (_host is not { } host)
            return;

        _monitors = host.Monitors;
        _playback.RefreshPacing(_monitors);
        if (_editor != null && ShouldFinishEditingOnTopologyChange(host.Monitors))
            FinishEditing();
    }

    bool ShouldFinishEditingOnTopologyChange(IReadOnlyList<MonitorInfo> currentMonitors) {
        if (_editingSceneId == null || _editingMonitors == null)
            return true;

        var activeForScene = new List<MonitorInfo>();
        foreach (var monitor in currentMonitors) {
            if (Mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal)) {
                activeForScene.Add(monitor);
            }
        }

        return !activeForScene.SequenceEqual(_editingMonitors);
    }

    void OnHostStateChanged(object? sender, EventArgs e) {
        if (_host is not { } host)
            return;

        if (host.CurrentMode == CoupMode.Detached) {
            var failure = host.AttachResults.Values.FirstOrDefault(static result => !result.Succeeded).FailureReason;
            if (failure is null)
                _log.LogInformation("Desktop host detached via panic hotkey.");
            else
                _log.LogError("Desktop host detached due to attach failure: {Failure}", failure);
            Disable();
            if (failure is null)
                Status = "已通过快捷键停用";
            else
                Notice = $"桌面挂载失败：{failure}";
            return;
        }

        _monitors = host.Monitors;
        _playback.RefreshPacing(_monitors);
        IsEnabled = true;
        IsPanicHotKeyRegistered = host.IsPanicHotKeyRegistered;
        if (_suppressHostStateRefresh)
            return;

        bool canStillEdit = _editingSceneId != null && !host.IsRecovering &&
            Mounted.Values.Any(m => string.Equals(m.SceneId, _editingSceneId, StringComparison.Ordinal));
        if (_editor != null && (!canStillEdit || !_editor.ReassertZOrder(host.LastTree)))
            FinishEditing();

        UpdatePointerObserver();
        UpdatePauseEvaluation();
        RefreshRuntimeState(notifyActiveChanged: true);
        Notice = IsPanicHotKeyRegistered ? null : HotKeyUnavailable;
    }

    void UpdatePauseEvaluation() => _playback.Update(
        _host is { CurrentMode: CoupMode.WallpaperUnderlay, IsRecovering: false } host ? host.Monitors : null,
        _editingSceneId);

    void OnPausedChanged() {
        UpdateStatusText();
        RefreshDisplays();
    }

    void OnPoolSceneSaved(string sceneId) {
        if (_disposed)
            return;
        SceneSaved?.Invoke(sceneId);
    }

    void OnPoolStateChanged() {
        if (_disposed || _suppressHostStateRefresh)
            return;
        RefreshPersistenceState();
        RefreshDisplays();
    }

    void OnScreensChanged(object? sender, EventArgs e) {
        CloseIdentifiers();
        if (_host == null) {
            RefreshTopologySnapshot();
            _log.LogDebug("Display topology changed ({Count} monitor(s)).", _monitors.Count);
            _assignments.EnsureKnownAssignments(_monitors, allowPersist: _library.RecoveryNotice == null);
            RefreshRuntimeState(notifyActiveChanged: true);
        }
    }

    void RefreshTopologySnapshot() {
        if (_host is { Monitors.Count: > 0 } host) {
            _monitors = host.Monitors;
            return;
        }

        if (OperatingSystem.IsWindows()) {
            try {
                _monitors = MonitorTopologyManager.EnumerateMonitors();
                return;
            } catch (Win32Exception ex) {
                // Fall back to Avalonia screen enumeration if Win32 monitor query fails.
                _log.LogWarning(ex, "Win32 monitor enumeration failed; falling back to Avalonia screens.");
            }
        }

        var screens = _screens.All;
        var fallback = new MonitorInfo[screens.Count];
        for (int i = 0; i < screens.Count; i++) {
            var screen = screens[i];
            var bounds = new PixelRect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Right, screen.Bounds.Bottom);
            var work = new PixelRect(screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Right, screen.WorkingArea.Bottom);
            var insets = new PixelInsets(work.Left - bounds.Left, work.Top - bounds.Top,
                bounds.Right - work.Right, bounds.Bottom - work.Bottom);
            var id = $"SCREEN-{i + 1}";
            fallback[i] = new MonitorInfo(0, id, screen.IsPrimary, bounds, work, insets, screen.Scaling, id, $"显示器 {i + 1}");
        }
        _monitors = fallback;
    }

    void RefreshRuntimeState(bool notifyActiveChanged) {
        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(_monitors);
        ActiveSceneId = _monitors.Count > 0
            ? (_assignments.ResolveSceneId(DisplaySlot.Wallpaper(primaryId ?? string.Empty), primaryId)
                ?? _monitors.Select(m => _assignments.ResolveSceneId(DisplaySlot.Wallpaper(m.PersistentId), primaryId))
                    .FirstOrDefault(static id => id != null))
            : _assignments.ResolveDefaultSceneId(null);

        RefreshPersistenceState();
        CanEdit = GetEditableSceneIds().Count > 0;
        UpdateStatusText();
        RefreshDisplays();

        if (notifyActiveChanged)
            ActiveSceneChanged?.Invoke();
    }

    void RefreshPersistenceState() {
        Storage = _pool.PickPrimaryOrFailingStorage(ActiveSceneId) ?? _idleStorage;
        SaveFailures = _pool.GetSaveFailures();
        SceneNotices = _pool.GetSceneNotices();
    }

    void UpdateStatusText() {
        if (_host is not { } host || host.CurrentMode == CoupMode.Detached)
            return;

        var mode = host.CurrentMode == CoupMode.WallpaperUnderlay ? "壁纸模式" : "接管模式";
        if (host.IsRecovering) {
            Status = $"{mode} 正在恢复";
            return;
        }
        if (host.Monitors.Count == 0) {
            Status = "等待连接显示器";
            return;
        }

        int mountedCount = Mounted.Count;
        if (mountedCount == 0) {
            Status = _displayErrors.Count > 0
                ? $"{mode} 运行中 · 壁纸加载异常"
                : $"{mode} 运行中 · 原生桌面";
            return;
        }

        int pausedMounted = _playback.PausedCount;
        var suffix = pausedMounted > 0 && pausedMounted >= mountedCount ? " · 已自动暂停" : string.Empty;
        Status = mountedCount < host.Monitors.Count
            ? $"{mode} 运行中 · {mountedCount}/{host.Monitors.Count} 台显示器{suffix}"
            : $"{mode} 运行中 · {host.Monitors.Count} 台显示器{suffix}";
    }

    void RefreshDisplays() {
        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(_monitors);
        var displays = new DisplayInfo[_monitors.Count];
        bool isRecovering = _host is { IsRecovering: true };

        for (int i = 0; i < _monitors.Count; i++) {
            var monitor = _monitors[i];
            var persistentId = PersistentId(monitor);
            var refreshRateHz = monitor.RefreshRateHz;
            var targetFpsOverride = GetDisplayTargetFpsOverride(persistentId);
            var effectiveTargetFps = targetFpsOverride ?? TargetFps;
            var name = string.IsNullOrWhiteSpace(monitor.FriendlyName) ? monitor.DeviceName : monitor.FriendlyName;
            var assignedSceneId = _assignments.ResolveSceneId(DisplaySlot.Wallpaper(persistentId), primaryId);
            MountedMonitor? entry = null;
            bool mounted = monitor.MonitorId != 0 && Mounted.TryGetValue(monitor.MonitorId, out entry);
            bool isPaused = mounted && _playback.IsPaused(monitor.MonitorId);
            string? errorNotice = _displayErrors.GetValueOrDefault(persistentId);
            if (errorNotice == null && _host is { } host && monitor.MonitorId != 0 &&
                host.AttachResults.TryGetValue(monitor.MonitorId, out var attach) && !attach.Succeeded) {
                errorNotice = attach.FailureReason;
            }

            bool canEdit = IsEnabled && !isRecovering && _editor == null && mounted &&
                _pool.TryGet(entry!.SceneId, out var instance) && !instance.IsReadOnly;

            string statusText;
            if (!IsEnabled) {
                statusText = assignedSceneId == null ? "原生桌面" : "未启用";
            } else if (isRecovering) {
                statusText = "正在恢复";
            } else if (errorNotice != null) {
                statusText = "加载失败";
            } else if (assignedSceneId == null) {
                statusText = "原生桌面";
            } else if (!mounted) {
                statusText = "未挂载";
            } else if (string.Equals(_editingSceneId, entry!.SceneId, StringComparison.Ordinal)) {
                statusText = "编辑中";
            } else if (isPaused) {
                statusText = "已自动暂停";
            } else {
                statusText = "运行中";
            }

            displays[i] = new DisplayInfo(
                PersistentId: persistentId,
                MonitorId: monitor.MonitorId,
                Number: i + 1,
                Name: name,
                Width: monitor.MonitorBounds.Width,
                Height: monitor.MonitorBounds.Height,
                Scale: monitor.DpiScale,
                IsPrimary: monitor.IsPrimary,
                AssignedSceneId: assignedSceneId,
                StatusText: statusText,
                ErrorNotice: errorNotice,
                IsPaused: isPaused,
                CanEdit: canEdit,
                RefreshRateHz: refreshRateHz,
                TargetFpsOverride: targetFpsOverride,
                EffectiveTargetFps: effectiveTargetFps,
                X: monitor.MonitorBounds.Left,
                Y: monitor.MonitorBounds.Top);
        }

        Displays = displays;
    }

}
