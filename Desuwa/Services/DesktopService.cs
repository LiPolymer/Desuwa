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
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Models;
using Desuwa.Views;

namespace Desuwa.Services;

public sealed partial class DesktopService : ObservableObject, IDisposable {
    readonly Window _main;
    readonly PluginRegistry _registry;
    readonly SceneLibrary _library;
    readonly AppSettings _settings;
    readonly DisplayAssignmentStore _assignments;
    readonly SceneRuntimePool _pool;
    readonly ScenePersistence _idleStorage;
    readonly Dictionary<nint, MountedMonitor> _mounted = [];
    readonly Dictionary<string, string> _displayErrors = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<nint> _pausedMonitors = [];
    readonly HashSet<nint> _evaluatedPausedMonitors = [];
    readonly Screens _screens;
    readonly List<DisplayIdentifierWindow> _identifiers = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _pauseTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    IReadOnlyList<MonitorInfo> _monitors = [];
    AvaloniaDesktopHost? _host;
    EditorSession? _editor;
    string? _editingSceneId;
    List<MonitorInfo>? _editingMonitors;
    WallpaperPausePolicy _pausePolicy;
    int _targetFps;
    bool _suppressHostStateRefresh;
    bool _disposed;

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
        get => _pausePolicy;
        set {
            if (_pausePolicy == value)
                return;
            _pausePolicy = value;
            UpdatePauseEvaluation();
        }
    }

    public int TargetFps {
        get => _targetFps;
        set {
            var normalized = FrameRateLimits.Normalize(value);
            if (_targetFps == normalized)
                return;
            _targetFps = normalized;
            ApplyFramePacingToAllMounted();
            RefreshDisplays();
        }
    }

    internal DesktopService(Window main, PluginRegistry registry, SceneLibrary library, AppSettings settings) {
        _main = main;
        _registry = registry;
        _library = library;
        _settings = settings;
        _pausePolicy = settings.PausePolicy;
        _targetFps = FrameRateLimits.Normalize(settings.TargetFps);
        _screens = main.Screens;

        _assignments = new DisplayAssignmentStore(settings, library);
        _pool = new SceneRuntimePool(library, registry, OnPoolSceneSaved, OnPoolStateChanged);
        _idleStorage = new ScenePersistence(null, registry);
        Storage = _idleStorage;

        _screens.Changed += OnScreensChanged;
        _timer.Tick += (_, _) => CloseIdentifiers();
        _pauseTimer.Tick += (_, _) => EvaluatePauseState();

        RefreshTopologySnapshot();
        _assignments.EnsureKnownAssignments(_monitors, allowPersist: library.RecoveryNotice == null);
        RefreshRuntimeState(notifyActiveChanged: false);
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
        _mounted.Values.Any(m => string.Equals(m.SceneId, sceneId, StringComparison.Ordinal));

    public bool CanEditScene(string sceneId) {
        if (_editor != null || _host is not { IsRecovering: false, CurrentMode: not CoupMode.Detached })
            return false;
        if (string.IsNullOrWhiteSpace(sceneId) || !_pool.TryGet(sceneId, out var instance) || instance.IsReadOnly)
            return false;
        return _mounted.Values.Any(m => string.Equals(m.SceneId, sceneId, StringComparison.Ordinal));
    }

    public IReadOnlyList<string> GetRunningSceneIds() {
        if (!IsEnabled || _mounted.Count == 0)
            return [];

        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var display in Displays.OrderByDescending(static d => d.IsPrimary).ThenBy(static d => d.Number)) {
            if (display.MonitorId != 0 &&
                _mounted.TryGetValue(display.MonitorId, out var entry) &&
                seen.Add(entry.SceneId)) {
                ordered.Add(entry.SceneId);
            }
        }

        foreach (var entry in _mounted.Values) {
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

    public int? GetDisplayTargetFpsOverride(string persistentId) {
        if (string.IsNullOrWhiteSpace(persistentId))
            return null;
        return _settings.DisplayTargetFps.TryGetValue(persistentId.Trim(), out var value) &&
            FrameRateLimits.IsValid(value)
            ? value
            : null;
    }

    public void SetDisplayTargetFps(string persistentId, int? fpsOverride) {
        if (string.IsNullOrWhiteSpace(persistentId))
            return;

        var key = persistentId.Trim();
        int? normalized = fpsOverride.HasValue ? FrameRateLimits.Normalize(fpsOverride.Value) : null;

        bool changed;
        if (normalized.HasValue) {
            changed = !_settings.DisplayTargetFps.TryGetValue(key, out var existing) || existing != normalized.Value;
            if (changed)
                _settings.DisplayTargetFps[key] = normalized.Value;
        } else {
            changed = _settings.DisplayTargetFps.Remove(key);
        }

        if (!changed)
            return;

        _settings.Save();
        ApplyFramePacingForDisplay(key);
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

        bool allAlreadyMatch = true;
        foreach (var id in targets) {
            var currentAssigned = _assignments.ResolveSceneId(DisplaySlot.Wallpaper(id), primaryId);
            if (!string.Equals(currentAssigned, sceneId, StringComparison.Ordinal) || _displayErrors.ContainsKey(id)) {
                allAlreadyMatch = false;
                break;
            }
            if (IsEnabled && monitorByPersistent.TryGetValue(id, out var monitor)) {
                bool isMounted = _mounted.TryGetValue(monitor.MonitorId, out var mounted);
                if (sceneId == null ? isMounted : (!isMounted || !string.Equals(mounted!.SceneId, sceneId, StringComparison.Ordinal))) {
                    allAlreadyMatch = false;
                    break;
                }
            }
        }

        if (allAlreadyMatch) {
            if (enable && !IsEnabled)
                Enable(_settings.DesktopMode);
            return !enable || IsEnabled;
        }

        if (_editingSceneId != null && IsEditingAffectedByTargets(targets, sceneId, monitorByPersistent))
            FinishEditing();

        if (!EnsureRetiringScenesFlushed(targets, sceneId, monitorByPersistent))
            return false;

        var snapshot = _assignments.CaptureSnapshot(targets);
        var previousErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in targets) {
            if (_displayErrors.TryGetValue(id, out var err))
                previousErrors[id] = err;
        }

        var updates = targets.Select(id => (
            DisplaySlot.Wallpaper(id),
            sceneId,
            monitorByPersistent.TryGetValue(id, out var monitor) && monitor.IsPrimary)).ToArray();

        if (!IsEnabled)
            return AssignWhileDisabled(targets, updates, sceneId, enable, snapshot, previousErrors);

        return AssignWhileEnabled(targets, updates, sceneId, monitorByPersistent, snapshot, previousErrors);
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
                Enable(_settings.DesktopMode);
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

        var affected = _mounted.Values
            .Where(m => string.Equals(m.SceneId, sceneId, StringComparison.Ordinal))
            .ToArray();
        var swapped = new List<(MountedMonitor Entry, SceneSurface OldSurface, SceneSurface NewSurface)>(affected.Length);
        bool committed = false;

        try {
            foreach (var entry in affected) {
                var oldSurface = entry.Surface;
                var newSurface = nextInstance.CreateSurface(oldSurface.DisplayName);
                ApplyFramePacing(newSurface, entry.PersistentId, ResolveMonitorRefreshRateHz(entry.MonitorId, entry.PersistentId));
                newSurface.SetPaused(_pausedMonitors.Contains(entry.MonitorId));
                newSurface.PointerPreviewRequirementChanged += UpdatePointerObserver;
                entry.Window.Content = newSurface;
                oldSurface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
                entry.Surface = newSurface;
                swapped.Add((entry, oldSurface, newSurface));
            }

            _pool.CommitReload(sceneId, nextInstance);
            committed = true;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            Notice = $"无法重新加载壁纸：{ex.Message}";
            return false;
        } finally {
            if (!committed) {
                foreach (var (entry, oldSurface, newSurface) in swapped) {
                    newSurface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
                    entry.Window.Content = oldSurface;
                    oldSurface.PointerPreviewRequirementChanged += UpdatePointerObserver;
                    entry.Surface = oldSurface;
                }
                nextInstance.Dispose();
            }
        }

        UpdatePointerObserver();
        UpdatePauseEvaluation();
        RefreshRuntimeState(notifyActiveChanged: true);
        return true;
    }

    internal bool ReplaceScene(string oldSceneId, string? replacementSceneId, bool enable = false) {
        if (string.IsNullOrWhiteSpace(oldSceneId))
            return false;

        if (_host == null)
            RefreshTopologySnapshot();

        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(_monitors);
        var affectedIds = _monitors
            .Select(NormalizePersistentId)
            .Where(id => string.Equals(_assignments.ResolveSceneId(DisplaySlot.Wallpaper(id), primaryId),
                oldSceneId, StringComparison.Ordinal))
            .ToArray();

        if (affectedIds.Length > 0 && !AssignDisplays(affectedIds, replacementSceneId, enable))
            return false;

        _assignments.ReplaceStoredSceneReferences(oldSceneId, replacementSceneId, save: true);
        if (!_pool.TryGet(oldSceneId, out _))
            _pool.DiscardPending(oldSceneId);
        RefreshRuntimeState(notifyActiveChanged: true);
        return true;
    }

    public void Enable(DesktopMode mode) {
        FinishEditing();
        var target = mode switch {
            DesktopMode.Wallpaper => CoupMode.WallpaperUnderlay,
            DesktopMode.Coup => CoupMode.ProgmanTakeover,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        _displayErrors.Clear();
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
            Disable();
            Notice = $"无法启用桌面：{ex.Message}";
        }
    }

    public void Disable() {
        FinishEditing();
        CanEdit = false;
        IsEnabled = false;
        IsPanicHotKeyRegistered = false;
        _pauseTimer.Stop();
        _pausedMonitors.Clear();
        _displayErrors.Clear();
        if (_host is { } host) {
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
            if (_mounted.TryGetValue(monitor.MonitorId, out var entry) &&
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
            _editor = new EditorSession(instance.Session, instance.Storage, FinishEditing);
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
        foreach (var entry in _mounted.Values) {
            if (string.Equals(entry.PersistentId, persistentId, StringComparison.OrdinalIgnoreCase))
                return EditScene(entry.SceneId);
        }
        return false;
    }

    internal void EditDesktop() {
        var editable = GetEditableSceneIds().FirstOrDefault();
        if (editable != null)
            EditScene(editable);
    }

    internal void CloseEditor() => CloseEditorInternal(saveAndTouch: true);

    void CloseEditorInternal(bool saveAndTouch) {
        if (_editor is not { } editor) {
            if (saveAndTouch) {
                _pool.FlushAll();
                RefreshPersistenceState();
            }
            return;
        }

        var editedSceneId = _editingSceneId;
        _editor = null;
        _editingSceneId = null;
        _editingMonitors = null;
        editor.Dispose();
        UpdatePointerObserver();
        UpdatePauseEvaluation();

        if (saveAndTouch && editedSceneId != null) {
            _pool.TryGetStorage(editedSceneId)?.Save();
            try {
                if (_assignments.HasPreset(editedSceneId))
                    _library.Touch(editedSceneId);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Notice = $"无法更新壁纸库时间：{ex.Message}";
            }
        }

        RefreshRuntimeState(notifyActiveChanged: false);
    }

    void FinishEditing() {
        if (_editor is not null)
            ShowMainWindow();
    }

    internal void ShowMainWindow() {
        CloseEditor();
        if (!_main.IsVisible)
            _main.Show();
        if (_main.WindowState == WindowState.Minimized)
            _main.WindowState = WindowState.Normal;
        _main.Activate();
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
        _pauseTimer.Stop();
        CloseEditor();
        _screens.Changed -= OnScreensChanged;
        CloseIdentifiers();
        Disable();
        _pool.Dispose();
        _idleStorage.Dispose();
    }

    bool AssignWhileDisabled(
        List<string> targets,
        (DisplaySlot Slot, string? SceneId, bool IsPrimary)[] updates,
        string? sceneId,
        bool enable,
        DisplayAssignmentStore.AssignmentSnapshot snapshot,
        Dictionary<string, string> previousErrors) {
        if (enable && sceneId != null) {
            var preloaded = _pool.Acquire(sceneId, out var loadError);
            if (preloaded is null) {
                Notice = loadError ?? "无法加载壁纸场景。";
                return false;
            }
        }

        foreach (var id in targets)
            _displayErrors.Remove(id);
        _assignments.SetAssignments(updates, save: false);

        if (enable) {
            Enable(_settings.DesktopMode);
            if (!IsEnabled) {
                if (sceneId != null)
                    _pool.ReleaseIfUnused(sceneId);
                RestoreErrors(targets, previousErrors);
                _assignments.RestoreSnapshot(snapshot, save: false);
                RefreshRuntimeState(notifyActiveChanged: false);
                return false;
            }
            if (sceneId != null)
                _pool.ReleaseIfUnused(sceneId);
        } else {
            Notice = null;
        }

        _settings.Save();
        RefreshRuntimeState(notifyActiveChanged: true);
        return true;
    }

    bool AssignWhileEnabled(
        List<string> targets,
        (DisplaySlot Slot, string? SceneId, bool IsPrimary)[] updates,
        string? sceneId,
        Dictionary<string, MonitorInfo> monitorByPersistent,
        DisplayAssignmentStore.AssignmentSnapshot snapshot,
        Dictionary<string, string> previousErrors) {
        if (_host is not { } host)
            return false;

        SceneRuntimeInstance? targetInstance = null;
        if (sceneId != null) {
            targetInstance = _pool.Acquire(sceneId, out var loadError);
            if (targetInstance is null) {
                Notice = loadError ?? "无法加载壁纸场景。";
                return false;
            }
        }

        var swapped = new List<(MountedMonitor Entry, string OldSceneId, SceneSurface OldSurface, SceneSurface NewSurface)>();
        var syncedMonitors = new List<MonitorInfo>();
        bool applied = false;
        _assignments.SetAssignments(updates, save: false);
        _suppressHostStateRefresh = true;

        try {
            foreach (var id in targets) {
                _displayErrors.Remove(id);
                if (!monitorByPersistent.TryGetValue(id, out var monitor))
                    continue;

                if (sceneId == null) {
                    host.SyncMonitor(monitor.MonitorId);
                    syncedMonitors.Add(monitor);
                } else if (_mounted.TryGetValue(monitor.MonitorId, out var entry)) {
                    if (string.Equals(entry.SceneId, sceneId, StringComparison.Ordinal))
                        continue;

                    var oldSceneId = entry.SceneId;
                    var oldSurface = entry.Surface;
                    var newSurface = targetInstance!.CreateSurface(monitor.DeviceName);
                    ApplyFramePacing(newSurface, NormalizePersistentId(monitor), monitor.RefreshRateHz);
                    newSurface.SetPaused(_pausedMonitors.Contains(monitor.MonitorId));
                    newSurface.PointerPreviewRequirementChanged += UpdatePointerObserver;
                    entry.Window.Content = newSurface;
                    oldSurface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
                    entry.SceneId = sceneId;
                    entry.Surface = newSurface;
                    swapped.Add((entry, oldSceneId, oldSurface, newSurface));
                } else {
                    host.SyncMonitor(monitor.MonitorId);
                    if (_host is null || host.CurrentMode == CoupMode.Detached)
                        return false;
                    if (!_mounted.ContainsKey(monitor.MonitorId)) {
                        Notice = _displayErrors.GetValueOrDefault(id) ?? "无法在目标显示器上应用壁纸。";
                        return false;
                    }
                    syncedMonitors.Add(monitor);
                }
            }

            applied = true;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception) {
            Notice = $"无法应用壁纸：{ex.Message}";
            return false;
        } finally {
            if (!applied) {
                _assignments.RestoreSnapshot(snapshot, save: false);
                RestoreErrors(targets, previousErrors);

                foreach (var (entry, oldSceneId, oldSurface, newSurface) in swapped) {
                    newSurface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
                    bool canRestore = _host is { CurrentMode: not CoupMode.Detached } &&
                        _mounted.TryGetValue(entry.MonitorId, out var current) &&
                        ReferenceEquals(current, entry);
                    if (canRestore) {
                        entry.Window.Content = oldSurface;
                        oldSurface.PointerPreviewRequirementChanged += UpdatePointerObserver;
                        entry.SceneId = oldSceneId;
                        entry.Surface = oldSurface;
                        _pool.ReleaseSurface(sceneId!, newSurface);
                    } else {
                        _pool.ReleaseSurface(oldSceneId, oldSurface);
                        _pool.ReleaseSurface(sceneId!, newSurface);
                    }
                }

                if (_host is { CurrentMode: not CoupMode.Detached } activeHost) {
                    foreach (var monitor in syncedMonitors)
                        activeHost.SyncMonitor(monitor.MonitorId);
                }

                if (sceneId != null)
                    _pool.ReleaseIfUnused(sceneId);
            }

            _suppressHostStateRefresh = false;

            if (!applied) {
                UpdatePointerObserver();
                UpdatePauseEvaluation();
                RefreshRuntimeState(notifyActiveChanged: false);
            }
        }

        _settings.Save();
        foreach (var (_, oldSceneId, oldSurface, _) in swapped)
            _pool.ReleaseSurface(oldSceneId, oldSurface);

        if (_host is { CurrentMode: not CoupMode.Detached }) {
            Notice = IsPanicHotKeyRegistered ? null : "紧急快捷键不可用，请通过主页停用桌面或从托盘退出。";
            UpdatePointerObserver();
            UpdatePauseEvaluation();
        }
        RefreshRuntimeState(notifyActiveChanged: true);
        return true;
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
                _mounted.TryGetValue(monitor.MonitorId, out var entry) &&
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
        if (_mounted.Count == 0)
            return true;

        var targetMonitorIds = new HashSet<nint>();
        foreach (var id in targets) {
            if (monitorByPersistent.TryGetValue(id, out var monitor))
                targetMonitorIds.Add(monitor.MonitorId);
        }

        var remainingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var impactedScenes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (monitorId, entry) in _mounted) {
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

    void RestoreErrors(IEnumerable<string> targets, Dictionary<string, string> previousErrors) {
        foreach (var id in targets) {
            if (previousErrors.TryGetValue(id, out var err))
                _displayErrors[id] = err;
            else
                _displayErrors.Remove(id);
        }
    }

    DesktopWindow? CreateDesktopWindow(MonitorInfo monitor, CoupMode mode) {
        var monitors = _host is { Monitors.Count: > 0 } host ? host.Monitors : _monitors;
        _monitors = monitors;
        _assignments.EnsureKnownAssignments(monitors, allowPersist: _library.RecoveryNotice == null);

        var persistentId = NormalizePersistentId(monitor);
        var primaryId = DisplayAssignmentStore.GetPrimaryPersistentId(monitors);
        var sceneId = _assignments.ResolveSceneId(DisplaySlot.Wallpaper(persistentId), primaryId);
        _displayErrors.Remove(persistentId);

        if (sceneId is null)
            return null;

        var instance = _pool.Acquire(sceneId, out var error);
        if (instance is null) {
            _displayErrors[persistentId] = error ?? "无法加载壁纸场景。";
            return null;
        }

        SceneSurface surface;
        try {
            surface = instance.CreateSurface(monitor.DeviceName);
            ApplyFramePacing(surface, persistentId, monitor.RefreshRateHz);
            surface.PointerPreviewRequirementChanged += UpdatePointerObserver;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            _displayErrors[persistentId] = $"无法创建壁纸表面：{ex.Message}";
            _pool.ReleaseIfUnused(sceneId);
            return null;
        }

        var window = new DesktopWindow {
            Title = $"Desuwa · {(string.IsNullOrWhiteSpace(monitor.FriendlyName) ? monitor.DeviceName : monitor.FriendlyName)}",
            Content = surface
        };

        var entry = new MountedMonitor(monitor.MonitorId, persistentId, sceneId, window, surface);
        _mounted[monitor.MonitorId] = entry;

        window.Closing += (_, e) => {
            if (e.CloseReason == WindowCloseReason.WindowClosing &&
                string.Equals(_editingSceneId, entry.SceneId, StringComparison.Ordinal)) {
                FinishEditing();
            }
        };

        window.Closed += (_, _) => {
            if (_mounted.TryGetValue(entry.MonitorId, out var current) && ReferenceEquals(current, entry)) {
                _mounted.Remove(entry.MonitorId);
                _pausedMonitors.Remove(entry.MonitorId);
            }

            entry.Surface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
            _pool.ReleaseSurface(entry.SceneId, entry.Surface);

            if (string.Equals(_editingSceneId, entry.SceneId, StringComparison.Ordinal))
                _editor?.RequestFinish();

            if (!_suppressHostStateRefresh && !_disposed)
                RefreshRuntimeState(notifyActiveChanged: false);
        };

        return window;
    }

    void ClearPointerPreview(string? sceneId) {
        foreach (var entry in _mounted.Values) {
            if (sceneId == null || string.Equals(entry.SceneId, sceneId, StringComparison.Ordinal))
                entry.Surface.PreviewPointer(null);
        }
    }

    void UpdatePointerObserver() {
        if (_host is { } host) {
            host.EnableUnderlayPointerObserver = _mounted.Values.Any(entry =>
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
            if (!_mounted.TryGetValue(monitor.MonitorId, out var entry) ||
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
        ApplyFramePacingToAllMounted();
        if (_editor != null && ShouldFinishEditingOnTopologyChange(host.Monitors))
            FinishEditing();
    }

    bool ShouldFinishEditingOnTopologyChange(IReadOnlyList<MonitorInfo> currentMonitors) {
        if (_editingSceneId == null || _editingMonitors == null)
            return true;

        var activeForScene = new List<MonitorInfo>();
        foreach (var monitor in currentMonitors) {
            if (_mounted.TryGetValue(monitor.MonitorId, out var entry) &&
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
            Disable();
            if (failure is null)
                Status = "已通过快捷键停用";
            else
                Notice = $"桌面挂载失败：{failure}";
            return;
        }

        _monitors = host.Monitors;
        ApplyFramePacingToAllMounted();
        if (_suppressHostStateRefresh)
            return;

        IsEnabled = true;
        IsPanicHotKeyRegistered = host.IsPanicHotKeyRegistered;

        bool canStillEdit = _editingSceneId != null && !host.IsRecovering &&
            _mounted.Values.Any(m => string.Equals(m.SceneId, _editingSceneId, StringComparison.Ordinal));
        if (_editor != null && (!canStillEdit || !_editor.ReassertZOrder(host.LastTree)))
            FinishEditing();

        UpdatePointerObserver();
        UpdatePauseEvaluation();
        RefreshRuntimeState(notifyActiveChanged: true);
        Notice = IsPanicHotKeyRegistered ? null : "紧急快捷键不可用，请通过主页停用桌面或从托盘退出。";
    }

    void UpdatePauseEvaluation() {
        bool monitor = _host is { CurrentMode: CoupMode.WallpaperUnderlay, IsRecovering: false }
            && _pausePolicy != WallpaperPausePolicy.Never
            && _mounted.Values.Any(entry => !string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal));

        if (monitor) {
            if (!_pauseTimer.IsEnabled)
                _pauseTimer.Start();
            EvaluatePauseState();
        } else {
            _pauseTimer.Stop();
            bool changed = _pausedMonitors.Count > 0;
            _pausedMonitors.Clear();
            foreach (var entry in _mounted.Values)
                entry.Surface.SetPaused(false);
            if (_host != null) {
                UpdateStatusText();
                if (changed)
                    RefreshDisplays();
            }
        }
    }

    void EvaluatePauseState() {
        if (_host is not { CurrentMode: CoupMode.WallpaperUnderlay, IsRecovering: false } host)
            return;

        _evaluatedPausedMonitors.Clear();
        if (OperatingSystem.IsWindows()) {
            var candidates = new List<MonitorInfo>(_mounted.Count);
            foreach (var monitor in host.Monitors) {
                if (_mounted.TryGetValue(monitor.MonitorId, out var entry) &&
                    !string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal)) {
                    candidates.Add(monitor);
                }
            }
            if (candidates.Count > 0)
                WallpaperPauseMonitor.EvaluatePausedMonitors(candidates, _pausePolicy, _evaluatedPausedMonitors);
        }

        bool changed = !_pausedMonitors.SetEquals(_evaluatedPausedMonitors);
        if (changed) {
            _pausedMonitors.Clear();
            foreach (var id in _evaluatedPausedMonitors)
                _pausedMonitors.Add(id);
        }

        foreach (var (monitorId, entry) in _mounted) {
            bool paused = !string.Equals(entry.SceneId, _editingSceneId, StringComparison.Ordinal) &&
                _pausedMonitors.Contains(monitorId);
            entry.Surface.SetPaused(paused);
        }

        if (changed) {
            UpdateStatusText();
            RefreshDisplays();
        }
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
            } catch (Win32Exception) {
                // Fall back to Avalonia screen enumeration if Win32 monitor query fails.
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

        var mode = host.CurrentMode == CoupMode.WallpaperUnderlay ? DesktopMode.Wallpaper : DesktopMode.Coup;
        if (host.IsRecovering) {
            Status = $"{mode} 正在恢复";
            return;
        }
        if (host.Monitors.Count == 0) {
            Status = "等待连接显示器";
            return;
        }

        int mountedCount = _mounted.Count;
        if (mountedCount == 0) {
            Status = _displayErrors.Count > 0
                ? $"{mode} 运行中 · 壁纸加载异常"
                : $"{mode} 运行中 · 原生桌面";
            return;
        }

        int pausedMounted = _mounted.Keys.Count(_pausedMonitors.Contains);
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
            var persistentId = NormalizePersistentId(monitor);
            var refreshRateHz = NormalizeRefreshRateHz(monitor.RefreshRateHz);
            var targetFpsOverride = GetDisplayTargetFpsOverride(persistentId);
            var effectiveTargetFps = targetFpsOverride ?? _targetFps;
            var name = string.IsNullOrWhiteSpace(monitor.FriendlyName) ? monitor.DeviceName : monitor.FriendlyName;
            var assignedSceneId = _assignments.ResolveSceneId(DisplaySlot.Wallpaper(persistentId), primaryId);
            MountedMonitor? entry = null;
            bool mounted = monitor.MonitorId != 0 && _mounted.TryGetValue(monitor.MonitorId, out entry);
            if (mounted)
                ApplyFramePacing(entry!.Surface, persistentId, refreshRateHz);
            bool isPaused = mounted && _pausedMonitors.Contains(monitor.MonitorId);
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
                EffectiveTargetFps: effectiveTargetFps);
        }

        Displays = displays;
    }

    int ResolveEffectiveTargetFps(string persistentId) =>
        GetDisplayTargetFpsOverride(persistentId) ?? _targetFps;

    double ResolveMonitorRefreshRateHz(nint monitorId, string persistentId) {
        if (monitorId != 0) {
            foreach (var monitor in _monitors) {
                if (monitor.MonitorId == monitorId)
                    return NormalizeRefreshRateHz(monitor.RefreshRateHz);
            }
        }

        foreach (var monitor in _monitors) {
            if (string.Equals(NormalizePersistentId(monitor), persistentId, StringComparison.OrdinalIgnoreCase))
                return NormalizeRefreshRateHz(monitor.RefreshRateHz);
        }

        return 60.0;
    }

    static double NormalizeRefreshRateHz(double refreshRateHz) =>
        double.IsFinite(refreshRateHz) && refreshRateHz is >= 15.0 and <= 1000.0
            ? refreshRateHz
            : 60.0;

    void ApplyFramePacing(SceneSurface surface, string persistentId, double refreshRateHz) {
        var effectiveFps = ResolveEffectiveTargetFps(persistentId);
        var mode = FrameRateLimits.GetMode(effectiveFps);
        surface.DisplayRefreshRateHz = NormalizeRefreshRateHz(refreshRateHz);
        surface.FrameRateMode = mode;
        if (mode == FrameRateMode.Fixed)
            surface.TargetFps = FrameRateLimits.GetFixedFps(effectiveFps);
    }

    void ApplyFramePacingToAllMounted() {
        if (_mounted.Count == 0)
            return;
        foreach (var entry in _mounted.Values) {
            var refreshRateHz = ResolveMonitorRefreshRateHz(entry.MonitorId, entry.PersistentId);
            ApplyFramePacing(entry.Surface, entry.PersistentId, refreshRateHz);
        }
    }

    void ApplyFramePacingForDisplay(string persistentId) {
        if (_mounted.Count == 0)
            return;
        foreach (var entry in _mounted.Values) {
            if (string.Equals(entry.PersistentId, persistentId, StringComparison.OrdinalIgnoreCase)) {
                var refreshRateHz = ResolveMonitorRefreshRateHz(entry.MonitorId, entry.PersistentId);
                ApplyFramePacing(entry.Surface, entry.PersistentId, refreshRateHz);
            }
        }
    }

    static string NormalizePersistentId(MonitorInfo monitor) =>
        string.IsNullOrWhiteSpace(monitor.PersistentId) ? monitor.DeviceName : monitor.PersistentId;

    sealed class MountedMonitor(
        nint monitorId,
        string persistentId,
        string sceneId,
        DesktopWindow window,
        SceneSurface surface) {
        internal nint MonitorId { get; } = monitorId;
        internal string PersistentId { get; } = persistentId;
        internal string SceneId { get; set; } = sceneId;
        internal DesktopWindow Window { get; } = window;
        internal SceneSurface Surface { get; set; } = surface;
    }
}
