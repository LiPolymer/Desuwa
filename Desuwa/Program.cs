using Avalonia;
using System;
using Desuwa.Coup.Avalonia;

namespace Desuwa;

sealed class Program {
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => ConfigureApp(HasTransparencyFlag(args), ParseCompositionMode(args))
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp() => ConfigureApp(enableTransparency: false, preferredComposition: null);

    internal static bool HasTransparencyFlag(string[]? args) => args is not null && Array.IndexOf(args, "--transparent") >= 0;

    internal static Win32CompositionMode? ParseCompositionMode(string[]? args) {
        if (args is null)
            return null;

        foreach (string arg in args) {
            if (!arg.StartsWith("--composition=", StringComparison.OrdinalIgnoreCase))
                continue;

            return arg["--composition=".Length..].ToLowerInvariant() switch {
                "winui" => Win32CompositionMode.WinUIComposition,
                "dcomp" => Win32CompositionMode.DirectComposition,
                "redirection" => Win32CompositionMode.RedirectionSurface,
                "dxgi" => Win32CompositionMode.LowLatencyDxgiSwapChain,
                _ => null,
            };
        }

        return null;
    }

    static AppBuilder ConfigureApp(bool enableTransparency, Win32CompositionMode? preferredComposition)
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseDesuwaCoup(enableTransparency, preferredComposition)
            #if DEBUG
            .WithDeveloperTools()
            #endif
            .WithInterFont()
            .LogToTrace();
}