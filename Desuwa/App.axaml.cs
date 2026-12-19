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

    internal static void LoadBuiltIns(PluginLoader loader) {
        loader.Load(new BuiltInPlugin());
        loader.Load(new MissingContentPlugin());
    }

    public override void Initialize() {
        LoadBuiltIns(Plugins);
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool silent = desktop.Args?.Contains("--silent", StringComparer.OrdinalIgnoreCase) == true;

            var settings = AppSettings.Load();
            var library = new SceneLibrary(AppSettings.DefaultDirectory, Plugins.Registry);

            var main = new MainWindow();
            _mainWindow = main;
            var assets = new AssetServices(new AssetLibrary(AppSettings.DefaultDirectory, Plugins.Registry));
            var displays = new DesktopService(main, library, assets, settings);
            _displays = displays;
            var model = new MainViewModel(displays, library, assets, settings, main, RequestExit);
            main.DataContext = model;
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
                if (!_exiting && !displays.FlushAll()) {
                    e.Cancel = true;
                    ShowMainWindowInternal();
                }
            };
            desktop.Exit += (_, _) => {
                model.Gallery.Dispose();
                displays.Dispose();
            };

            if (settings.AutoEnableWallpaper)
                displays.Enable();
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
        while (!_displays.FlushAll()) {
            ShowMainWindowInternal();
            var failures = _displays.SaveFailures;
            var details = failures.Count > 0
                ? string.Join(Environment.NewLine, failures.Select(static f => f.Message).Distinct())
                : "部分场景尚未保存。";
            var result = await new FAContentDialog {
                Title = "场景尚未保存",
                Content = details,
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
