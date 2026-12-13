using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Modifiers.Appearance;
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
            var main = new MainWindow();
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Path.Combine(local, "Desuwa", "scene.json");
            var storage = new ScenePersistence(path, Plugins.Registry, CreateDesktopScene);
            var session = new SceneSession(storage.Document, Plugins.Registry);
            var displays = new DesktopService(main, session, storage);
            _displays = displays;
            main.DataContext = new MainViewModel(displays, RequestExit);
            main.Closing += (_, e) => {
                if (e.CloseReason == WindowCloseReason.WindowClosing) {
                    e.Cancel = true;
                    main.Hide();
                }
            };
            desktop.MainWindow = main;
            desktop.ShutdownRequested += (_, e) => {
                displays.CloseEditor();
                if (!_exiting && !storage.Flush()) {
                    e.Cancel = true;
                    displays.ShowMainWindow();
                }
            };
            desktop.Exit += (_, _) => {
                displays.Dispose();
                if (!_exiting)
                    storage.Flush();
                storage.Dispose();
                session.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    static SceneDocument CreateDesktopScene() {
        var root = new ContainerElement { Name = "Desktop" };
        var clock = new ClockElement { Name = "Clock" };
        clock.Modifiers.Add(new BackgroundModifier());
        clock.Modifiers.Add(new PaddingModifier { Left = 24, Top = 12, Right = 24, Bottom = 12 });
        root.Children.Add(clock);
        var position = ((FreeArrangement)root.Arrangement).GetPlacement(clock);
        position.X = 128;
        position.Y = 96;
        return new SceneDocument(root);
    }

    void ShowMainWindow(object? sender, EventArgs e) => _displays?.ShowMainWindow();

    void ExitApplication(object? sender, EventArgs e) => RequestExit();

    async void RequestExit() {
        if (_exiting || _displays == null || ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        _exiting = true;
        _displays.CloseEditor();
        var storage = _displays.Storage;
        while (!storage.Flush()) {
            _displays.ShowMainWindow();
            var result = await new FAContentDialog {
                Title = "场景尚未保存",
                Content = storage.Failure,
                PrimaryButtonText = "重试保存",
                SecondaryButtonText = "不保存并退出",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Primary
            }.ShowAsync(desktop.MainWindow!);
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
