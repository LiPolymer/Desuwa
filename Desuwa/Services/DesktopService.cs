using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.Editor;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Models;
using Desuwa.Views;

namespace Desuwa.Services;

public sealed record DisplayInfo(int Number, int Width, int Height, double Scale, bool IsPrimary);

public sealed partial class DesktopService : ObservableObject, IDisposable {
    readonly Window _main;
    readonly Dictionary<nint, DesktopWindow> _windows = [];
    EditorSession? _editor;
    readonly Screens _screens;
    readonly SceneSession _session;
    readonly List<DisplayIdentifierWindow> _identifiers = [];
    AvaloniaDesktopHost? _host;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    [ObservableProperty] public partial IReadOnlyList<DisplayInfo> Displays { get; private set; } = [];
    [ObservableProperty] public partial bool IsEnabled { get; private set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial bool IsPanicHotKeyRegistered { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "未启用";
    [ObservableProperty] public partial string? Notice { get; private set; }

    public ScenePersistence Storage { get; }

    internal DesktopService(Window main, SceneSession session, ScenePersistence storage) {
        Storage = storage;
        _main = main;
        _screens = main.Screens;
        _session = session;
        _screens.Changed += OnScreensChanged;
        _timer.Tick += (_, _) => CloseIdentifiers();
        RefreshDisplays();
    }

    public void Enable(DesktopMode mode) {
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
        var window = new DesktopWindow {
            Title = $"Desuwa · {monitor.DeviceName}",
            Content = _session.CreateSurface(monitor.DeviceName)
        };
        _windows.Add(monitor.MonitorId, window);
        window.Closing += (_, e) => {
            if (e.CloseReason == WindowCloseReason.WindowClosing)
                FinishEditing();
        };
        window.Closed += (_, _) => {
            _windows.Remove(monitor.MonitorId);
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
        Storage.Save();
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
        var mode = host.CurrentMode == CoupMode.WallpaperUnderlay ? DesktopMode.Wallpaper : DesktopMode.Coup;
        Status = host.IsRecovering ? $"{mode} 正在恢复" :
            host.Monitors.Count == 0 ? "等待连接显示器" : $"{mode} 运行中 · {host.Monitors.Count} 台显示器";
        Notice = IsPanicHotKeyRegistered ? null : "紧急快捷键不可用，请通过主页停用桌面或从托盘退出。";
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
        CloseEditor();
        _screens.Changed -= OnScreensChanged;
        CloseIdentifiers();
        Disable();
    }
}
