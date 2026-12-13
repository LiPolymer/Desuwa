using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Models;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public sealed record DesktopModeOption(DesktopMode Mode, string Description);

public sealed partial class HomeViewModel : ViewModelBase {
    readonly AppSettings _settings;

    public IReadOnlyList<DesktopModeOption> Modes { get; } = [
        new(DesktopMode.Wallpaper, "画布位于原生图标下方，保留 Windows 桌面交互。"),
        new(DesktopMode.Coup, "画布位于原生图标上方，可能拦截桌面点击。")
    ];

    [ObservableProperty] public partial DesktopModeOption SelectedMode { get; set; }
    public DesktopService Desktop { get; }
    public IRelayCommand IdentifyDisplaysCommand { get; }
    public IRelayCommand EditDesktopCommand { get; }

    internal HomeViewModel(DesktopService desktop, AppSettings settings) {
        Desktop = desktop;
        _settings = settings;
        SelectedMode = Modes.FirstOrDefault(m => m.Mode == settings.DesktopMode) ?? Modes[0];
        IdentifyDisplaysCommand = new RelayCommand(desktop.IdentifyDisplays);
        EditDesktopCommand = new RelayCommand(desktop.EditDesktop);
    }

    partial void OnSelectedModeChanged(DesktopModeOption value) {
        if (value is null)
            return;
        _settings.DesktopMode = value.Mode;
        _settings.Save();
        if (Desktop.IsEnabled)
            Desktop.Enable(value.Mode);
    }

    [RelayCommand]
    void ToggleDesktop() {
        if (Desktop.IsEnabled)
            Desktop.Disable();
        else
            Desktop.Enable(SelectedMode.Mode);
    }
}
