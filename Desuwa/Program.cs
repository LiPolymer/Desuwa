using Avalonia;
using System;
using Desuwa.Coup.Avalonia;
using Desuwa.Services;

namespace Desuwa;

sealed class Program {
    [STAThread]
    public static void Main(string[] args) {
        // The crash page is a separate process. It must not start a session or catch its own errors.
        bool crashPage = CrashReporter.TryGetReportPath(args, out _);
        if (!crashPage) {
            Telemetry.Init(args);
            CrashReporter.InstallProcessHandlers();
        }
        try {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        } catch (Exception ex) when (!crashPage) {
            // Startup failures never reach a dispatcher, so report them here.
            var record = CrashReporter.Capture(ex, "Program.Main", fatal: true);
            CrashReporter.Relaunch(record);
            Environment.ExitCode = 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseDesuwaCoup(enableTransparency: true)
            #if DEBUG
            .WithDeveloperTools()
            #endif
            .LogToTrace();
}
