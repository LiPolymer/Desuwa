using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Desuwa.Coup;
using Desuwa.Models;

namespace Desuwa.Services;

internal enum PauseReason { None, Fullscreen, Maximized, Screensaver, DesktopUnavailable }

[SupportedOSPlatform("windows")]
internal static class WallpaperPauseMonitor {
    const int GwlExStyle = -20;
    const nint WsExTransparent = 0x00000020;
    const nint WsExToolWindow = 0x00000080;
    const nint WsExLayered = 0x00080000;
    const uint LwaAlpha = 0x00000002;
    const uint SpiGetScreensaverRunning = 0x0072;
    const uint DwmwaCloaked = 14;
    const uint DesktopReadObjects = 0x0001;

    static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal) {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Shell_InputMethodTrayWnd", "NotifyIconOverflowWindow"
    };

    internal static void EvaluatePausedMonitors(IReadOnlyList<MonitorInfo> monitors, WallpaperPausePolicy policy,
        Dictionary<nint, PauseReason> pausedMonitors) {
        pausedMonitors.Clear();
        if (monitors.Count == 0 || policy == WallpaperPausePolicy.Never || !OperatingSystem.IsWindows())
            return;

        var reason = GetDesktopPauseReason();
        if (reason != PauseReason.None) {
            foreach (var monitor in monitors)
                pausedMonitors.Add(monitor.MonitorId, reason);
            return;
        }

        var selfProcessId = (uint)Environment.ProcessId;
        var classBuffer = new char[128];

        EnumWindows((hwnd, _) => {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == selfProcessId)
                return true;

            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
            if ((exStyle & WsExToolWindow) != 0 || (exStyle & WsExTransparent) != 0)
                return true;

            if ((exStyle & WsExLayered) != 0 &&
                GetLayeredWindowAttributes(hwnd, out uint _, out var alpha, out var flags) &&
                (flags & LwaAlpha) != 0 && alpha == 0)
                return true;

            int classLength = GetClassName(hwnd, classBuffer, classBuffer.Length);
            if (classLength > 0 && IgnoredClasses.Contains(new string(classBuffer, 0, classLength)))
                return true;

            if (!GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                return true;

            bool zoomed = policy == WallpaperPausePolicy.Maximized && IsZoomed(hwnd);
            foreach (var monitor in monitors) {
                if (pausedMonitors.ContainsKey(monitor.MonitorId))
                    continue;
                if (IsFullscreenMatch(rect, monitor.MonitorBounds))
                    pausedMonitors.Add(monitor.MonitorId, PauseReason.Fullscreen);
                else if (zoomed && IsMaximizedMatch(rect, monitor.WorkAreaBounds))
                    pausedMonitors.Add(monitor.MonitorId, PauseReason.Maximized);
            }

            return pausedMonitors.Count < monitors.Count;
        }, 0);
    }

    static PauseReason GetDesktopPauseReason() {
        if (SystemParametersInfo(SpiGetScreensaverRunning, 0, out bool screensaver, 0) && screensaver)
            return PauseReason.Screensaver;

        nint desktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desktop == 0)
            return PauseReason.DesktopUnavailable;

        CloseDesktop(desktop);
        return PauseReason.None;
    }

    static bool IsFullscreenMatch(NativeRect rect, PixelRect bounds) {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return false;
        if (rect.Left <= bounds.Left + 2 && rect.Top <= bounds.Top + 2 &&
            rect.Right >= bounds.Right - 2 && rect.Bottom >= bounds.Bottom - 2)
            return true;
        var overlap = OverlapArea(rect, bounds);
        var total = (long)bounds.Width * bounds.Height;
        return overlap * 100 >= total * 98;
    }

    static bool IsMaximizedMatch(NativeRect rect, PixelRect workArea) {
        if (workArea.Width <= 0 || workArea.Height <= 0)
            return false;
        var overlap = OverlapArea(rect, workArea);
        var total = (long)workArea.Width * workArea.Height;
        return overlap * 100 >= total * 90;
    }

    static long OverlapArea(NativeRect rect, PixelRect bounds) {
        long left = Math.Max(rect.Left, bounds.Left);
        long top = Math.Max(rect.Top, bounds.Top);
        long right = Math.Min(rect.Right, bounds.Right);
        long bottom = Math.Min(rect.Bottom, bounds.Bottom);
        return right > left && bottom > top ? (right - left) * (bottom - top) : 0;
    }

    delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint hwnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint hwnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(nint hwnd, int nIndex);

    [DllImport("user32.dll")]
    static extern bool GetLayeredWindowAttributes(nint hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll")]
    static extern bool CloseDesktop(nint hDesktop);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(nint hwnd, uint dwAttribute, out int pvAttribute, int cbAttribute);
}
