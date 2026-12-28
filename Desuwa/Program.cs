using Avalonia;
using Avalonia.Logging;
using System;
using Desuwa.Coup.Avalonia;
using Desuwa.Services;

namespace Desuwa;

sealed class Program {
    [STAThread]
    public static void Main(string[] args) {
        // The crash page is a separate process. It must not start a session or catch its own errors.
        bool crashPage = CrashReporter.TryGetReportPath(args, out _);
        ConsoleHost.EnsureConsole();
        if (!crashPage) {
            ConsoleHost.PrintSplash();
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
        } finally {
            CrashReporter.Logger = null;
            AppLogging.Factory.Dispose();
            AppLogging.ResetGlobalFactory();
        }
    }

    public static AppBuilder BuildAvaloniaApp() {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Avalonia's default cache cannot retain even one 4K BGRA background
            // between video redraws. Budget for several layers, not a reservation.
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 192L * 1024 * 1024 })
            .UseDesuwaCoup(enableTransparency: true);
#if DEBUG
        builder.WithDeveloperTools();
#endif
        Logger.Sink = new AvaloniaLoggingSink(LogEventLevel.Warning);
        return builder;
    }
}
