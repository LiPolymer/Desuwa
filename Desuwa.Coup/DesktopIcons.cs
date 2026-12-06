using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

/// <summary>Queries and toggles Windows Explorer's native "Show desktop icons" state.</summary>
public static class DesktopIcons
{
    const nuint ToggleDesktopIconsCommand = 0x7402;
    const string ListViewClassName = "SysListView32";

    public static bool? AreVisible()
    {
        nint listView = FindIconListView(out _);
        return listView == 0 ? null : IsWindowVisible(listView) != 0;
    }

    public static bool TrySetVisible(bool visible)
    {
        nint listView = FindIconListView(out nint defView);
        if (listView == 0)
            return false;

        if ((IsWindowVisible(listView) != 0) == visible)
            return true;

        SendMessageTimeoutW(defView, WmCommand, ToggleDesktopIconsCommand, 0, SmtoAbortIfHung, 1000, out _);
        return (IsWindowVisible(listView) != 0) == visible;
    }

    public static bool? Toggle()
    {
        nint listView = FindIconListView(out nint defView);
        if (listView == 0)
            return null;

        SendMessageTimeoutW(defView, WmCommand, ToggleDesktopIconsCommand, 0, SmtoAbortIfHung, 1000, out _);
        return IsWindowVisible(listView) != 0;
    }

    static nint FindIconListView(out nint defView)
    {
        defView = DesktopTreeProbe.Probe(allowSpawnWorker: false).ShellDefViewHwnd;
        return defView == 0 ? 0 : FindWindowExW(defView, 0, ListViewClassName, null);
    }
}
