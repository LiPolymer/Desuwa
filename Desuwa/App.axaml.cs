using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using Desuwa.ViewModels;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;
using BuiltInPlugin = Desuwa.CorePlugin.CorePlugin;

namespace Desuwa;

public partial class App : Application {
    DesktopService? _displays;
    Window? _mainWindow;
    bool _exiting;
    public PluginLoader Plugins { get; } = new();

    public override void Initialize() {
        Plugins.Load(new BuiltInPlugin());
        Plugins.Load(new MissingContentPlugin());
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool silent = desktop.Args?.Contains("--silent", StringComparer.OrdinalIgnoreCase) == true;

            var settings = AppSettings.Load();
            var library = new SceneLibrary(AppSettings.DefaultDirectory, Plugins.Registry, settings.ActiveSceneId);
            if (settings.ActiveSceneId != library.ActiveSceneId) {
                settings.ActiveSceneId = library.ActiveSceneId;
                settings.Save();
            }

            var main = new MainWindow();
            _mainWindow = main;
            var displays = new DesktopService(main, Plugins.Registry, library, settings);
            _displays = displays;
            main.DataContext = new MainViewModel(displays, library, settings, main, RequestExit);
            main.Closing += (_, e) => {
                if (e.CloseReason == WindowCloseReason.WindowClosing) {
                    e.Cancel = true;
                    main.Hide();
                }
            };

            if (!silent)
                desktop.MainWindow = main;

            desktop.ShutdownRequested += (_, e) => {
                displays.CloseEditor();
                if (!_exiting && !displays.Storage.Flush()) {
                    e.Cancel = true;
                    ShowMainWindowInternal();
                }
            };
            desktop.Exit += (_, _) => {
                displays.Dispose();
            };

            if (settings.AutoEnableWallpaper)
                displays.Enable(settings.DesktopMode);
        }

        base.OnFrameworkInitializationCompleted();
    }

    void ShowMainWindowInternal() {
        if (_displays is null || _mainWindow is null)
            return;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow is null)
            desktop.MainWindow = _mainWindow;
        _displays.ShowMainWindow();
    }

    void ShowMainWindow(object? sender, EventArgs e) => ShowMainWindowInternal();

    void ExitApplication(object? sender, EventArgs e) => RequestExit();

    async void RequestExit() {
        if (_exiting || _displays == null || _mainWindow == null ||
            ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        _exiting = true;
        _displays.CloseEditor();
        var storage = _displays.Storage;
        while (!storage.Flush()) {
            ShowMainWindowInternal();
            var result = await new FAContentDialog {
                Title = "场景尚未保存",
                Content = storage.Failure,
                PrimaryButtonText = "重试保存",
                SecondaryButtonText = "不保存并退出",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Primary
            }.ShowAsync(_mainWindow);
            if (result == FAContentDialogResult.Secondary)
                break;
            if (result != FAContentDialogResult.Primary) {
                _exiting = false;
                return;
            }
        }
        desktop.Shutdown();
    }
}
