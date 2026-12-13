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
using Desuwa.Framework.Scene;
using Desuwa.Models;
using Desuwa.Views;

namespace Desuwa.Services;

public sealed record DisplayInfo(int Number, int Width, int Height, double Scale, bool IsPrimary);

public sealed partial class DesktopService : ObservableObject, IDisposable {
    readonly Window _main;
    readonly PluginRegistry _registry;
    readonly SceneLibrary _library;
    readonly AppSettings _settings;
    readonly Dictionary<nint, DesktopWindow> _windows = [];
    readonly HashSet<nint> _pausedMonitors = [];
    EditorSession? _editor;
    readonly Screens _screens;
    SceneSession _session;
    readonly List<DisplayIdentifierWindow> _identifiers = [];
    AvaloniaDesktopHost? _host;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _pauseTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    WallpaperPausePolicy _pausePolicy;
    int _targetFps;

    [ObservableProperty] public partial ScenePersistence Storage { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DisplayInfo> Displays { get; private set; } = [];
    [ObservableProperty] public partial bool IsEnabled { get; private set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial bool IsPanicHotKeyRegistered { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "未启用";
    [ObservableProperty] public partial string? Notice { get; private set; }

    public string? ActiveSceneId { get; private set; }
    public event Action? ActiveSceneChanged;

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
            var clamped = Math.Clamp(value, 5, 120);
            if (_targetFps == clamped)
                return;
            _targetFps = clamped;
            foreach (var window in _windows.Values) {
                if (window.Content is SceneSurface surface)
                    surface.TargetFps = clamped;
            }
        }
    }

    internal DesktopService(Window main, PluginRegistry registry, SceneLibrary library, AppSettings settings) {
        _main = main;
        _registry = registry;
        _library = library;
        _settings = settings;
        _pausePolicy = settings.PausePolicy;
        _targetFps = settings.TargetFps;
        _screens = main.Screens;

        var selected = library.Presets.FirstOrDefault(p => p.Id == settings.ActiveSceneId)
            ?? library.Presets.FirstOrDefault();
        ActiveSceneId = selected?.Id;
        Storage = new ScenePersistence(selected == null ? null : library.GetScenePath(selected.Id), registry);
        _session = new SceneSession(Storage.Document, registry);
        if (selected != null && settings.ActiveSceneId != selected.Id && library.RecoveryNotice == null) {
            settings.ActiveSceneId = selected.Id;
            settings.Save();
        }

        _screens.Changed += OnScreensChanged;
        _timer.Tick += (_, _) => CloseIdentifiers();
        _pauseTimer.Tick += (_, _) => EvaluatePauseState();
        RefreshDisplays();
    }

    internal bool SwitchScene(string sceneId, bool enable, bool reload = false) {
        if (!reload && ActiveSceneId == sceneId && !Storage.IsUnavailable) {
            if (enable && !IsEnabled)
                Enable(_settings.DesktopMode);
            return !enable || IsEnabled;
        }

        FinishEditing();
        if (!Storage.Flush()) {
            Notice = "当前场景尚未保存，请先解决保存问题后再切换壁纸。";
            return false;
        }

        var previousStorage = Storage;
        var previousSession = _session;
        var nextStorage = new ScenePersistence(_library.GetScenePath(sceneId), _registry);
        if (nextStorage.IsUnavailable) {
            Notice = nextStorage.Notice;
            nextStorage.Dispose();
            return false;
        }
        var nextSession = new SceneSession(nextStorage.Document, _registry);

        // Keep the old session and its surfaces alive until every display accepts the new one.
        var previousId = ActiveSceneId;
        var oldSurfaces = new List<(DesktopWindow Window, SceneSurface Surface)>(_windows.Count);
        var startHost = enable && !IsEnabled;
        bool applied = false;
        try {
            foreach (var window in _windows.Values) {
                var old = (SceneSurface)window.Content!;
                var surface = nextSession.CreateSurface(old.DisplayName);
                surface.TargetFps = _targetFps;
                oldSurfaces.Add((window, old));
                window.Content = surface;
                surface.PointerPreviewRequirementChanged += UpdatePointerObserver;
            }

            _session = nextSession;
            ActiveSceneId = sceneId;
            Storage = nextStorage;
            if (startHost) {
                Enable(_settings.DesktopMode);
                if (!IsEnabled)
                    return false;
            }
            applied = true;
        } catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            Notice = $"无法应用壁纸：{ex.Message}";
            return false;
        } finally {
            if (!applied) {
                if (startHost && _host != null) {
                    var error = Notice;
                    Disable();
                    Notice = error;
                }
                _session = previousSession;
                ActiveSceneId = previousId;
                Storage = previousStorage;
                foreach (var (window, surface) in oldSurfaces)
                    window.Content = surface;
                nextSession.Dispose();
                nextStorage.Dispose();
            }
        }
        _settings.ActiveSceneId = sceneId;
        _settings.Save();

        previousSession.Dispose();
        previousStorage.Dispose();

        if (_host is { IsRecovering: false } host && host.CurrentMode != CoupMode.Detached) {
            CanEdit = !Storage.IsReadOnly && host.Monitors.Count != 0 && _windows.Count == host.Monitors.Count;
            UpdatePointerObserver();
            UpdatePauseEvaluation();
            UpdateStatusText();
        }
        ActiveSceneChanged?.Invoke();
        return true;
    }

    public void Enable(DesktopMode mode) {
        if (Storage.IsUnavailable) {
            Notice = Storage.Notice;
            return;
        }
        FinishEditing();
        var target = mode switch {
            DesktopMode.Wallpaper => CoupMode.WallpaperUnderlay,
            DesktopMode.Coup => CoupMode.ProgmanTakeover,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        try {
            if (_host is null) {
                _host = new AvaloniaDesktopHost(CreateDesktopWindow) { ShowDetachedWindows = false };
                _host.MonitorsUpdated += OnMonitorsUpdated;
                _host.StateChanged += OnHostStateChanged;
                _host.UnderlayPointerObserved += OnUnderlayPointer;
                _host.Start(target);
            } else {
                ClearPointerPreview();
                _host.SwitchMode(target);
            }
        } catch (Win32Exception ex) {
            Disable();
            Notice = $"无法启用桌面：{ex.Message}";
        }
    }

    void ClearPointerPreview() {
        foreach (var window in _windows.Values)
            ((SceneSurface)window.Content!).PreviewPointer(null);
    }

    void UpdatePointerObserver() {
        if (_host is { } host)
            host.EnableUnderlayPointerObserver = _editor == null && _windows.Values.Any(
                static window => window.Content is SceneSurface { NeedsPointerPreview: true });
    }

    void OnUnderlayPointer(object? sender, UnderlayPointerSample sample) {
        if (_host is not { } host || _editor != null)
            return;
        if (sample.HasExited) {
            ClearPointerPreview();
            return;
        }
        var point = sample.ScreenPosition;
        foreach (var monitor in host.Monitors) {
            if (!_windows.TryGetValue(monitor.MonitorId, out var window) ||
                window.Content is not SceneSurface { NeedsPointerPreview: true } surface)
                continue;
            var bounds = monitor.MonitorBounds;
            surface.PreviewPointer(new Avalonia.Point((point.X - bounds.Left) / window.RenderScaling,
                (point.Y - bounds.Top) / window.RenderScaling));
        }
    }

    DesktopWindow CreateDesktopWindow(MonitorInfo monitor, CoupMode mode) {
        var surface = _session.CreateSurface(monitor.DeviceName);
        surface.TargetFps = _targetFps;
        surface.PointerPreviewRequirementChanged += UpdatePointerObserver;
        var window = new DesktopWindow {
            Title = $"Desuwa · {monitor.DeviceName}",
            Content = surface
        };
        _windows.Add(monitor.MonitorId, window);
        window.Closing += (_, e) => {
            if (e.CloseReason == WindowCloseReason.WindowClosing)
                FinishEditing();
        };
        window.Closed += (_, _) => {
            if (window.Content is SceneSurface currentSurface)
                currentSurface.PointerPreviewRequirementChanged -= UpdatePointerObserver;
            _windows.Remove(monitor.MonitorId);
            _pausedMonitors.Remove(monitor.MonitorId);
            CanEdit = false;
            _editor?.RequestFinish();
        };
        return window;
    }

    internal void EditDesktop() {
        if (!CanEdit || _editor is not null || _host is not { IsRecovering: false } host)
            return;

        CloseIdentifiers();
        try {
            _editor = new EditorSession(_session, Storage, FinishEditing);
            UpdatePauseEvaluation();
            UpdatePointerObserver();
            ClearPointerPreview();
            var error = _editor.Open(_main, host, _windows);
            if (error is not null) {
                CloseEditor();
                Notice = $"无法编辑桌面：{error}";
            }
        } catch (Win32Exception ex) {
            FinishEditing();
            Notice = $"无法编辑桌面：{ex.Message}";
        }
    }

    internal void CloseEditor() {
        if (_editor is not { } editor)
            return;
        _editor = null;
        editor.Dispose();
        UpdatePointerObserver();
        UpdatePauseEvaluation();
        Storage.Save();
        try {
            _library.Touch(ActiveSceneId!);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Notice = $"无法更新壁纸库时间：{ex.Message}";
        }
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

    public void Disable() {
        FinishEditing();
        CanEdit = false;
        _pauseTimer.Stop();
        _pausedMonitors.Clear();
        if (_host is { } host) {
            _host = null;
            host.MonitorsUpdated -= OnMonitorsUpdated;
            host.StateChanged -= OnHostStateChanged;
            host.UnderlayPointerObserved -= OnUnderlayPointer;
            host.Dispose();
        }
        IsEnabled = false;
        IsPanicHotKeyRegistered = false;
        Status = "已停用";
        Notice = null;
    }

    void OnMonitorsUpdated(object? sender, EventArgs e) => FinishEditing();

    void OnHostStateChanged(object? sender, EventArgs e) {
        if (_host is not { } host)
            return;

        if (host.CurrentMode == CoupMode.Detached) {
            var failure = host.AttachResults.Values.FirstOrDefault(result => !result.Succeeded).FailureReason;
            Disable();
            if (failure is null)
                Status = "已通过快捷键停用";
            else
                Notice = $"桌面挂载失败：{failure}";
            return;
        }

        CanEdit = !Storage.IsReadOnly && !host.IsRecovering && host.Monitors.Count != 0 && _windows.Count == host.Monitors.Count;
        if (!CanEdit || _editor?.ReassertZOrder(host.LastTree) == false)
            FinishEditing();
        UpdatePointerObserver();
        IsEnabled = true;
        IsPanicHotKeyRegistered = host.IsPanicHotKeyRegistered;
        UpdatePauseEvaluation();
        UpdateStatusText();
        Notice = IsPanicHotKeyRegistered ? null : "紧急快捷键不可用，请通过主页停用桌面或从托盘退出。";
    }

    void UpdatePauseEvaluation() {
        bool monitor = _host is { CurrentMode: CoupMode.WallpaperUnderlay, IsRecovering: false }
            && _editor == null && _pausePolicy != WallpaperPausePolicy.Never && _windows.Count > 0;
        if (monitor) {
            if (!_pauseTimer.IsEnabled)
                _pauseTimer.Start();
            EvaluatePauseState();
        } else {
            _pauseTimer.Stop();
            if (_pausedMonitors.Count > 0) {
                _pausedMonitors.Clear();
                foreach (var window in _windows.Values) {
                    if (window.Content is SceneSurface surface)
                        surface.SetPaused(false);
                }
            }
            if (_host != null)
                UpdateStatusText();
        }
    }

    void EvaluatePauseState() {
        if (_host is not { CurrentMode: CoupMode.WallpaperUnderlay, IsRecovering: false } host || _editor != null)
            return;
        if (OperatingSystem.IsWindows())
            WallpaperPauseMonitor.EvaluatePausedMonitors(host.Monitors, _pausePolicy, _pausedMonitors);
        else
            _pausedMonitors.Clear();

        foreach (var (monitorId, window) in _windows) {
            if (window.Content is SceneSurface surface)
                surface.SetPaused(_pausedMonitors.Contains(monitorId));
        }
        UpdateStatusText();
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
        var suffix = _pausedMonitors.Count > 0 && _pausedMonitors.Count >= host.Monitors.Count ? " · 已自动暂停" : string.Empty;
        Status = $"{mode} 运行中 · {host.Monitors.Count} 台显示器{suffix}";
    }

    void OnScreensChanged(object? sender, EventArgs e) {
        FinishEditing();
        CloseIdentifiers();
        RefreshDisplays();
    }

    void RefreshDisplays() {
        var screens = _screens.All;
        var displays = new DisplayInfo[screens.Count];
        for (int i = 0; i < screens.Count; i++) {
            var screen = screens[i];
            displays[i] = new DisplayInfo(i + 1, screen.Bounds.Width, screen.Bounds.Height, screen.Scaling, screen.IsPrimary);
        }
        Displays = displays;
    }

    public void IdentifyDisplays() {
        _timer.Stop();
        if (_identifiers.Count == 0) {
            var screens = _screens.All;
            for (int i = 0; i < screens.Count; i++) {
                var window = new DisplayIdentifierWindow { DataContext = Displays[i] };
                _identifiers.Add(window);
                window.ShowOn(screens[i]);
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
        _pauseTimer.Stop();
        CloseEditor();
        _screens.Changed -= OnScreensChanged;
        CloseIdentifiers();
        Disable();
        Storage.Flush();
        Storage.Dispose();
        _session.Dispose();
    }
}
