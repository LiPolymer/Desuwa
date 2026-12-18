using System;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Services;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public GalleryViewModel Gallery { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    [ObservableProperty] public partial ViewModelBase CurrentPage { get; set; }

    internal MainViewModel(DesktopService displays, SceneLibrary library, AppSettings settings, Window owner, Action exit) {
        Gallery = new GalleryViewModel(displays, library, owner, new AssetStore(AppSettings.DefaultDirectory));
        Settings = new SettingsViewModel(displays, library, settings, exit);
        Gallery.LibraryChanged += Settings.Displays.RefreshLibrary;
        Diagnostics = new DiagnosticsViewModel(displays);
        CurrentPage = Gallery;
    }
}
