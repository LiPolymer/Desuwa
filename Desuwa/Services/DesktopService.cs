using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Coup;
using Desuwa.Coup.Avalonia;
using Desuwa.Models;
using Desuwa.Views;

namespace Desuwa.Services;

public sealed record DisplayInfo(int Number, int Width, int Height, double Scale, bool IsPrimary);

public sealed partial class DesktopService : ObservableObject, IDisposable {
    readonly Screens _screens;
    readonly List<DisplayIdentifierWindow> _identifiers = [];
    AvaloniaDesktopHost? _host;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    [ObservableProperty] public partial IReadOnlyList<DisplayInfo> Displays { get; private set; } = [];
    [ObservableProperty] public partial bool IsEnabled { get; private set; }
    [ObservableProperty] public partial bool IsPanicHotKeyRegistered { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "未启用";
    [ObservableProperty] public partial string? Notice { get; private set; }

    public DesktopService(Screens screens) {
        _screens = screens;
        _screens.Changed += OnScreensChanged;
        _timer.Tick += (_, _) => CloseIdentifiers();
        RefreshDisplays();
    }

    public void Enable(DesktopMode mode) {
        var target = mode switch {
            DesktopMode.Wallpaper => CoupMode.WallpaperUnderlay,
            DesktopMode.Coup => CoupMode.ProgmanTakeover,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        try {
            if (_host is null) {
                _host = new AvaloniaDesktopHost((monitor, _) => new DesktopWindow {
                    Title = $"Desuwa · {monitor.DeviceName}"
                }) { ShowDetachedWindows = false };
                _host.StateChanged += OnHostStateChanged;
                _host.Start(target);
            } else {
                _host.SwitchMode(target);
            }
        } catch (Win32Exception ex) {
            Disable();
            Notice = $"无法启用桌面：{ex.Message}";
        }
    }

    public void Disable() {
        if (_host is { } host) {
            _host = null;
            host.StateChanged -= OnHostStateChanged;
            host.Dispose();
        }
        IsEnabled = false;
        IsPanicHotKeyRegistered = false;
        Status = "已停用";
        Notice = null;
    }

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

        IsEnabled = true;
        IsPanicHotKeyRegistered = host.IsPanicHotKeyRegistered;
        var mode = host.CurrentMode == CoupMode.WallpaperUnderlay ? DesktopMode.Wallpaper : DesktopMode.Coup;
        Status = host.IsRecovering ? $"{mode} 正在恢复" :
            host.Monitors.Count == 0 ? "等待连接显示器" : $"{mode} 运行中 · {host.Monitors.Count} 台显示器";
        Notice = IsPanicHotKeyRegistered ? null : "紧急快捷键不可用，请通过主页停用桌面或从托盘退出。";
    }

    void OnScreensChanged(object? sender, EventArgs e) {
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
        _screens.Changed -= OnScreensChanged;
        CloseIdentifiers();
        Disable();
    }
}
