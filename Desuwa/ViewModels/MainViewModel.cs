using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public HomeViewModel Home { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] public partial ViewModelBase CurrentPage { get; set; }

    internal MainViewModel(DesktopService displays, Action exit) {
        Home = new HomeViewModel(displays);
        Settings = new SettingsViewModel(displays, exit);
        CurrentPage = Home;
    }
}
