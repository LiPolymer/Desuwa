using System;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public HomeViewModel Home { get; }
    public GalleryViewModel Gallery { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] public partial ViewModelBase CurrentPage { get; set; }

    internal MainViewModel(DesktopService displays, SceneLibrary library, AppSettings settings, Window owner, Action exit) {
        Home = new HomeViewModel(displays, settings);
        Gallery = new GalleryViewModel(displays, library, owner, new AssetStore(AppSettings.DefaultDirectory));
        Settings = new SettingsViewModel(displays, settings, exit);
        CurrentPage = Home;
    }
}
