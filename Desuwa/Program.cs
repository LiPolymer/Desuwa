using Avalonia;
using System;
using Desuwa.Coup.Avalonia;

namespace Desuwa;

sealed class Program {
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseDesuwaCoup(enableTransparency: true)
            #if DEBUG
            .WithDeveloperTools()
            #endif
            .LogToTrace();
}