using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.ViewModels;
using Desuwa.Views;
using BuiltInPlugin = Desuwa.CorePlugin.CorePlugin;

namespace Desuwa;

public partial class App : Application {
    public PluginLoader Plugins { get; } = new();

    public override void Initialize() {
        Plugins.Load(new BuiltInPlugin());
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var main = new MainWindow();
            var displays = new DesktopService(main.Screens);
            main.DataContext = new MainViewModel(displays, () => desktop.Shutdown());
            main.Closing += (_, e) => {
                if (e.CloseReason == WindowCloseReason.WindowClosing) {
                    e.Cancel = true;
                    main.Hide();
                }
            };
            desktop.MainWindow = main;
            desktop.Exit += (_, _) => displays.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    void ShowMainWindow(object? sender, EventArgs e) {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
            return;

        if (!main.IsVisible)
            main.Show();
        if (main.WindowState == WindowState.Minimized)
            main.WindowState = WindowState.Normal;
        main.Activate();
    }

    void ExitApplication(object? sender, EventArgs e) =>
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
}
