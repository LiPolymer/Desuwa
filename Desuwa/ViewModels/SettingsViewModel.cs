using System;
using System.Collections.Generic;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Desuwa.ViewModels;

public sealed record ThemeOption(string Name, ThemeVariant? Variant);

public sealed partial class SettingsViewModel : ViewModelBase {
    public IReadOnlyList<ThemeOption> Themes { get; } = [
        new("跟随系统", null), new("浅色", ThemeVariant.Light), new("深色", ThemeVariant.Dark)
    ];

    public bool SupportsMica { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public string Version { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);
    public IRelayCommand ExitCommand { get; }

    [ObservableProperty] public partial ThemeOption Theme { get; set; }
    [ObservableProperty] public partial bool UseMica { get; set; }

    internal SettingsViewModel(Action exit) {
        Theme = Themes[0];
        UseMica = SupportsMica;
        ExitCommand = new RelayCommand(exit);
    }
}
