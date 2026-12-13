using Desuwa.Coup.Native;

namespace Desuwa.Coup;

public enum CoupMode
{
    Detached,
    ProgmanTakeover,
    WallpaperUnderlay,
}

public enum DesktopTopologyKind
{
    Unknown,
    LegacyWorkerW,
    RaisedDesktop,
}

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public PixelPoint Origin { get => new(Left, Top); }

    public int Width { get => Right - Left; }

    public int Height { get => Bottom - Top; }
}

public readonly record struct PixelInsets(int Left, int Top, int Right, int Bottom);

public sealed record MonitorInfo(
    nint MonitorId,
    string DeviceName,
    bool IsPrimary,
    PixelRect MonitorBounds,
    PixelRect WorkAreaBounds,
    PixelInsets WorkAreaInsets,
    double DpiScale,
    string PersistentId = "",
    string FriendlyName = "",
    double RefreshRateHz = 60);

public readonly record struct DesktopTreeSnapshot(
    DesktopTopologyKind TopologyKind,
    nint ProgmanHwnd,
    nint DefViewHostHwnd,
    nint ShellDefViewHwnd,
    nint WorkerWHwnd)
{
    public bool IsRaisedDesktop { get => TopologyKind == DesktopTopologyKind.RaisedDesktop; }

    public nint GetHostHwnd(CoupMode mode) => mode switch
    {
        CoupMode.ProgmanTakeover => DefViewHostHwnd,
        CoupMode.WallpaperUnderlay when IsRaisedDesktop && WorkerWHwnd != 0 => ProgmanHwnd,
        CoupMode.WallpaperUnderlay when TopologyKind == DesktopTopologyKind.LegacyWorkerW => WorkerWHwnd,
        _ => 0,
    };
}

public readonly record struct HotKeySpec(uint Modifiers, uint VirtualKey)
{
    public static HotKeySpec Default { get; } = new(NativeMethods.ModControl | NativeMethods.ModShift | NativeMethods.ModAlt, 'D');
}

public sealed record CoupOptions
{
    public HotKeySpec? PanicHotKey { get; init; } = HotKeySpec.Default;
}

public readonly record struct AttachResult(bool Succeeded, string? FailureReason, nint HostHwnd, PixelRect? MappedClientRect);

public sealed record ChildWindowInfo(
    nint Hwnd,
    string ClassName,
    uint ProcessId,
    string ProcessName,
    bool IsVisible,
    uint Style,
    uint ExStyle,
    PixelRect Bounds)
{
    public bool IsChild { get => (Style & NativeMethods.WsChild) != 0; }
    public bool IsLayered { get => (ExStyle & NativeMethods.WsExLayered) != 0; }
    public bool IsNoRedirectionBitmap { get => (ExStyle & NativeMethods.WsExNoRedirectionBitmap) != 0; }
    public bool IsToolWindow { get => (ExStyle & NativeMethods.WsExToolWindow) != 0; }
    public bool IsTransparent { get => (ExStyle & NativeMethods.WsExTransparent) != 0; }
}
