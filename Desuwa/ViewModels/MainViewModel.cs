using System;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.ViewModels;

public partial class MainViewModel : ViewModelBase {
    public GalleryViewModel Gallery { get; }
    internal AssetPageViewModel Assets { get; }
    public PluginsViewModel Plugins { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    internal MainViewModel(
        DesktopService displays,
        SceneLibrary library,
        AssetServices assets,
        PluginLoader pluginLoader,
        AppSettings settings,
        MainWindow owner,
        Action exit,
        Action restart,
        PluginStartup startup,
        RollingFileLoggerProvider logs) {
        var covers = new SceneCoverService(library, assets);
        Gallery = new GalleryViewModel(displays, library, owner, assets, covers, settings.Experience);
        var dependencies = new AssetDependencyIndex(library, assets.Library, displays);
        Assets = new AssetPageViewModel(assets.Library, library.Registry, dependencies, owner, entry => {
            Gallery.CreateFromAsset(entry);
            owner.ShowGallery();
        }, assets.Prefabs);
        Plugins = new PluginsViewModel(pluginLoader, settings, restart, startup);
        Settings = new SettingsViewModel(displays, library, settings, covers, exit);
        Gallery.LibraryChanged += Settings.Displays.RefreshLibrary;
        Diagnostics = new DiagnosticsViewModel(displays, logs, settings.Experience);
    }
}
