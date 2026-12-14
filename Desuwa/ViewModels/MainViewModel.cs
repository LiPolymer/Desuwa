using System;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public HomeViewModel Home { get; }
    public GalleryViewModel Gallery { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    [ObservableProperty] public partial ViewModelBase CurrentPage { get; set; }

    internal MainViewModel(DesktopService displays, SceneLibrary library, AppSettings settings, Window owner, Action exit) {
        Home = new HomeViewModel(displays, library, settings, owner);
        Gallery = new GalleryViewModel(displays, library, owner, new AssetStore(AppSettings.DefaultDirectory));
        Gallery.LibraryChanged += Home.RefreshLibrary;
        Settings = new SettingsViewModel(displays, settings, exit);
        Diagnostics = new DiagnosticsViewModel(displays);
        CurrentPage = Home;
    }
}
