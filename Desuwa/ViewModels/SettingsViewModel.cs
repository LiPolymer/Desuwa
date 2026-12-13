using System;
using System.Collections.Generic;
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

    public IReadOnlyList<ThemeOption> Themes { get; } = [
        new("跟随系统", null), new("浅色", ThemeVariant.Light), new("深色", ThemeVariant.Dark)
    ];

    public IReadOnlyList<PausePolicyOption> PausePolicies { get; } = [
        new("不暂停", WallpaperPausePolicy.Never),
        new("全屏应用时暂停", WallpaperPausePolicy.Fullscreen),
        new("最大化窗口时暂停", WallpaperPausePolicy.Maximized)
    ];

    public IReadOnlyList<FpsOption> FpsOptions { get; } = [
        new("30 FPS", 30),
        new("60 FPS", 60)
    ];

    public bool SupportsMica { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public string Version { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);
    public IRelayCommand ExitCommand { get; }

    [ObservableProperty] public partial ThemeOption Theme { get; set; }
    [ObservableProperty] public partial bool UseMica { get; set; }
    [ObservableProperty] public partial PausePolicyOption PausePolicy { get; set; }
    [ObservableProperty] public partial FpsOption TargetFps { get; set; }

    internal SettingsViewModel(DesktopService desktop, Action exit) {
        _desktop = desktop;
        Theme = Themes[0];
        UseMica = SupportsMica;
        PausePolicy = PausePolicies[1];
        TargetFps = FpsOptions[1];
        ExitCommand = new RelayCommand(exit);
    }

    partial void OnPausePolicyChanged(PausePolicyOption value) {
        if (value is not null)
            _desktop.PausePolicy = value.Policy;
    }

    partial void OnTargetFpsChanged(FpsOption value) {
        if (value is not null)
            _desktop.TargetFps = value.Fps;
    }
}
