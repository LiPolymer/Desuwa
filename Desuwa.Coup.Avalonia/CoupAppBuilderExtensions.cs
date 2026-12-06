using Avalonia;

namespace Desuwa.Coup.Avalonia;

public static class CoupAppBuilderExtensions {
    public static AppBuilder UseDesuwaCoup(this AppBuilder builder, bool enableTransparency = false,
        Win32CompositionMode? preferredCompositionMode = null) {
        IReadOnlyList<Win32CompositionMode> compositionModes = preferredCompositionMode is { } mode
            ? [mode, Win32CompositionMode.RedirectionSurface]
            : enableTransparency
                ? [Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface]
                : [Win32CompositionMode.LowLatencyDxgiSwapChain, Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface];

        return builder.With(new Win32PlatformOptions {
            RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            CompositionMode = compositionModes,
        });
    }
}
