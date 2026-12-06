using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

internal static class DesktopTreeProbe
{
    const string Progman = "Progman";
    const string DefView = "SHELLDLL_DefView";
    const string WorkerW = "WorkerW";

    internal static DesktopTreeSnapshot Probe(bool allowSpawnWorker)
    {
        DesktopTreeSnapshot snapshot = ReadTree();
        if (!allowSpawnWorker || snapshot.WorkerWHwnd != 0 || snapshot.ProgmanHwnd == 0)
            return snapshot;

        // Explorer's private request to separate the wallpaper from the icon view.
        SendMessageTimeoutW(snapshot.ProgmanHwnd, SpawnWorkerMessage, 0xD, 1, SmtoAbortIfHung, 1000, out _);
        return ReadTree();
    }

    static DesktopTreeSnapshot ReadTree()
    {
        IntPtr desktop = GetDesktopWindow();
        IntPtr progman = FindWindowExW(desktop, 0, Progman, null);
        if (progman == 0 || GetWindowThreadProcessId(progman, out uint shellProcess) == 0)
            return default;

        IntPtr progmanView = FindShellSibling(progman, 0, DefView, shellProcess);
        if (progmanView != 0)
        {
            IntPtr wallpaper = FindShellSibling(progman, progmanView, WorkerW, shellProcess);
            if (wallpaper != 0 || ((GetWindowLongW(progman, GwlExStyle) & WsExNoRedirectionBitmap) != 0 &&
                (GetWindowLongW(progmanView, GwlExStyle) & WsExLayered) != 0))
                return Snapshot(DesktopTopologyKind.RaisedDesktop, progman, progmanView, wallpaper);
        }

        IntPtr firstView = progmanView;
        for (nint host = 0; (host = FindShellSibling(desktop, host, WorkerW, shellProcess)) != 0;)
        {
            IntPtr view = FindShellSibling(host, 0, DefView, shellProcess);
            if (view == 0)
                continue;

            if (firstView == 0)
                firstView = view;

            IntPtr wallpaper = FindShellSibling(desktop, host, WorkerW, shellProcess);
            if (wallpaper != 0 && FindShellSibling(wallpaper, 0, DefView, shellProcess) == 0)
                return Snapshot(DesktopTopologyKind.LegacyWorkerW, progman, view, wallpaper);
        }

        if (progmanView != 0)
        {
            IntPtr wallpaper = FindShellSibling(desktop, progman, WorkerW, shellProcess);
            if (wallpaper != 0 && FindShellSibling(wallpaper, 0, DefView, shellProcess) == 0)
                return Snapshot(DesktopTopologyKind.LegacyWorkerW, progman, progmanView, wallpaper);
        }

        return Snapshot(DesktopTopologyKind.Unknown, progman, firstView, 0);
    }

    static DesktopTreeSnapshot Snapshot(DesktopTopologyKind kind, nint progman, nint view, nint wallpaper) =>
        new(kind, progman, view == 0 ? 0 : GetAncestor(view, GaParent), view, wallpaper);

    // FindWindowEx starts immediately below 'after' in the direct children's Z order.
    static nint FindShellSibling(nint parent, nint after, string className, uint shellProcess)
    {
        while ((after = FindWindowExW(parent, after, className, null)) != 0)
        {
            if (GetAncestor(after, GaParent) == parent &&
                GetWindowThreadProcessId(after, out uint process) != 0 && process == shellProcess)
                return after;
        }

        return 0;
    }
}
