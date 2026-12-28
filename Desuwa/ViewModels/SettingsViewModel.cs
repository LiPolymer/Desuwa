using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Models;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public sealed record ThemeOption(string Name, ThemeVariant? Variant);
public sealed record PausePolicyOption(string Name, WallpaperPausePolicy Policy);
public sealed record FpsOption(string Name, int Fps);

public sealed partial class SettingsViewModel : ViewModelBase {
    readonly DesktopService _desktop;
    readonly AppSettings _settings;
    readonly bool _initializing;

    public IReadOnlyList<ThemeOption> Themes { get; } = [
        new("跟随系统", null), new("浅色", ThemeVariant.Light), new("深色", ThemeVariant.Dark)
    ];

    public IReadOnlyList<PausePolicyOption> PausePolicies { get; } = [
        new("不暂停", WallpaperPausePolicy.Never),
        new("全屏应用时暂停", WallpaperPausePolicy.Fullscreen),
        new("最大化窗口时暂停", WallpaperPausePolicy.Maximized)
    ];

    public IReadOnlyList<FpsOption> FpsOptions { get; } = [
        new("30 FPS", FrameRateLimits.Fps30),
        new("60 FPS", FrameRateLimits.Fps60),
        new("120 FPS", FrameRateLimits.Fps120),
        new("165 FPS", FrameRateLimits.Fps165),
        new("240 FPS", FrameRateLimits.Fps240),
        new("无限制", FrameRateLimits.Unlimited),
        new("垂直同步", FrameRateLimits.VSync)
    ];

    public bool SupportsMica { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public bool SupportsStartup { get; } = OperatingSystem.IsWindows();
    public string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(App).Assembly.GetName().Version!.ToString(3);
    public IRelayCommand<string> OpenLinkCommand { get; }
    public IRelayCommand ExitCommand { get; }
    public DisplaySettingsViewModel Displays { get; }
    internal ExperienceSettings Experience => _settings.Experience;

    [ObservableProperty] public partial ThemeOption Theme { get; set; }
    [ObservableProperty] public partial bool UseMica { get; set; }
    [ObservableProperty] public partial PausePolicyOption PausePolicy { get; set; }
    [ObservableProperty] public partial FpsOption TargetFps { get; set; }
    [ObservableProperty] public partial bool LaunchAtStartup { get; set; }
    [ObservableProperty] public partial bool AutoEnableWallpaper { get; set; }

    internal SettingsViewModel(DesktopService desktop, SceneLibrary library, AppSettings settings, SceneCoverService covers, Action exit) {
        _desktop = desktop;
        _settings = settings;
        _initializing = true;
        Theme = Themes[Math.Clamp(settings.ThemeIndex, 0, Themes.Count - 1)];
        UseMica = SupportsMica && settings.UseMica;
        PausePolicy = PausePolicies.FirstOrDefault(p => p.Policy == settings.PausePolicy) ?? PausePolicies[1];
        int normalizedTargetFps = FrameRateLimits.Normalize(settings.TargetFps);
        TargetFps = FpsOptions.FirstOrDefault(f => f.Fps == normalizedTargetFps) ?? FpsOptions[1];
        AutoEnableWallpaper = settings.AutoEnableWallpaper;
        LaunchAtStartup = AppSettings.GetLaunchAtStartup();
        OpenLinkCommand = new RelayCommand<string>(OpenLink);
        ExitCommand = new RelayCommand(exit);
        Displays = new DisplaySettingsViewModel(desktop, library, settings, covers);
        _initializing = false;
    }

    partial void OnThemeChanged(ThemeOption value) {
        if (_initializing || value is null)
            return;
        for (int i = 0; i < Themes.Count; i++) {
            if (Themes[i] == value) {
                _settings.ThemeIndex = i;
                _settings.Save();
                break;
            }
        }
    }

    partial void OnUseMicaChanged(bool value) {
        if (_initializing)
            return;
        _settings.UseMica = value;
        _settings.Save();
    }

    partial void OnPausePolicyChanged(PausePolicyOption value) {
        if (value is null)
            return;
        _desktop.PausePolicy = value.Policy;
        if (!_initializing) {
            _settings.PausePolicy = value.Policy;
            _settings.Save();
        }
    }

    partial void OnTargetFpsChanged(FpsOption value) {
        if (value is null)
            return;
        _desktop.TargetFps = value.Fps;
        if (!_initializing) {
            _settings.TargetFps = value.Fps;
            _settings.Save();
        }
    }

    partial void OnAutoEnableWallpaperChanged(bool value) {
        if (_initializing)
            return;
        _settings.AutoEnableWallpaper = value;
        _settings.Save();
    }

    partial void OnLaunchAtStartupChanged(bool value) {
        if (_initializing)
            return;
        if (!AppSettings.SetLaunchAtStartup(value))
            LaunchAtStartup = AppSettings.GetLaunchAtStartup();
    }

    static void OpenLink(string? url) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return;
        try {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
            // Ignore when no default browser handler is available.
        }
    }
}
