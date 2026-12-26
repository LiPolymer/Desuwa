using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public GalleryViewModel Gallery { get; }
    internal AssetPageViewModel Assets { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    [ObservableProperty] public partial ViewModelBase CurrentPage { get; set; }

    internal MainViewModel(DesktopService displays, SceneLibrary library, AssetServices assets, AppSettings settings, MainWindow owner, Action exit) {
        var covers = new SceneCoverService(library, assets);
        Gallery = new GalleryViewModel(displays, library, owner, assets, covers);
        var dependencies = new AssetDependencyIndex(library, assets.Library, displays);
        Assets = new AssetPageViewModel(assets.Library, library.Registry, dependencies, owner, entry => {
            Gallery.CreateFromAsset(entry);
            owner.ShowGallery();
        }, assets.Prefabs);
        Settings = new SettingsViewModel(displays, library, settings, covers, exit);
        Gallery.LibraryChanged += Settings.Displays.RefreshLibrary;
        Diagnostics = new DiagnosticsViewModel(displays);
        CurrentPage = Gallery;
    }
}
