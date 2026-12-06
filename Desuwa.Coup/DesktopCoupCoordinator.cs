using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Desuwa.Coup.Native;
using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

/// <summary>Coordinates shell discovery and the caller's HWNDs. Notifications run on the message thread.</summary>
public sealed class DesktopCoupCoordinator : IDisposable
{
    const uint FrameStyles = WsPopup | WsCaption | WsThickFrame | WsSysMenu | WsMinimizeBox | WsMaximizeBox;
    const uint ExtendedFrameStyles = WsExDlgModalFrame | WsExWindowEdge | WsExClientEdge | WsExStaticEdge;
    readonly CoupMessagePump _pump;
    readonly Dictionary<nint, (CoupMode Mode, nint Wrapper)> _attachments = [];

    public DesktopCoupCoordinator(CoupOptions? options = null)
    {
        _pump = new CoupMessagePump((options ?? new CoupOptions()).PanicHotKey);
        _pump.TaskbarCreated += (_, args) => TaskbarCreated?.Invoke(this, args);
        _pump.DisplayChanged += (_, args) => DisplayChanged?.Invoke(this, args);
        _pump.SettingChanged += (_, args) => SettingChanged?.Invoke(this, args);
        _pump.PanicHotKeyPressed += (_, args) => PanicHotKeyPressed?.Invoke(this, args);
        _pump.PointerObserved += (_, sample) => UnderlayPointerObserved?.Invoke(this, sample);
    }

    public event EventHandler? TaskbarCreated;
    public event EventHandler? DisplayChanged;
    public event EventHandler? SettingChanged;
    public event EventHandler? PanicHotKeyPressed;
    public event EventHandler<UnderlayPointerSample>? UnderlayPointerObserved;

    public bool IsPanicHotKeyRegistered { get => _pump.IsPanicHotKeyRegistered; }

    public DesktopTreeSnapshot ProbeDesktopTree(bool allowSpawnWorker = false) => DesktopTreeProbe.Probe(allowSpawnWorker);

    public void SetUnderlayPointerObserverEnabled(bool enabled) =>
        _pump.SetPointerObserverEnabled(enabled, enabled ? ProbeDesktopTree() : default);

    public IReadOnlyList<MonitorInfo> RefreshMonitors() => MonitorTopologyManager.EnumerateMonitors();

    public bool IsValidWindow(nint hwnd) => IsWindow(hwnd) != 0;

    public unsafe IReadOnlyList<ChildWindowInfo> InspectHostChildren(nint hostHwnd)
    {
        if (!IsValidWindow(hostHwnd))
            return [];

        using var dpi = new MonitorTopologyManager.PhysicalDpiScope();
        var children = new List<ChildWindowInfo>();
        var buffer = stackalloc char[128];
        for (nint child = 0; (child = FindWindowExW(hostHwnd, child, null, null)) != 0;)
        {
            var len = GetClassNameW(child, buffer, 128);
            var className = len > 0 ? new string(buffer, 0, len) : string.Empty;
            GetWindowThreadProcessId(child, out var pid);
            var procName = ResolveProcessName(pid);
            var style = GetWindowLongW(child, GwlStyle);
            var exStyle = GetWindowLongW(child, GwlExStyle);
            var rect = GetWindowRect(child, out var r) != 0 ? new PixelRect(r.Left, r.Top, r.Right, r.Bottom) : default;
            children.Add(new ChildWindowInfo(child, className, pid, procName, IsWindowVisible(child) != 0, style, exStyle, rect));
        }

        return children;
    }

    private static string ResolveProcessName(uint pid)
    {
        if (pid == 0)
            return "Idle";

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return "?";
        }
    }

    /// <summary>Call on the thread that owns <paramref name="childHwnd"/>.</summary>
    public AttachResult Attach(CoupMode mode, MonitorInfo monitor, nint childHwnd, DesktopTreeSnapshot tree)
    {
        if (!IsOnOwningThread(childHwnd))
            return new(false, "The child HWND must belong to the calling UI thread.", 0, null);
        if (_attachments.ContainsKey(childHwnd))
            return new(false, "The child HWND is already attached.", tree.GetHostHwnd(mode), null);

        nint host = tree.GetHostHwnd(mode);
        if (!IsValidWindow(host))
            return new(false, "The requested desktop host is unavailable.", host, null);

        bool raisedUnderlay = mode == CoupMode.WallpaperUnderlay && tree.IsRaisedDesktop;
        if (raisedUnderlay && !IsUnderlayInOrder(tree, 0))
            return new(false, "The desktop icon view and wallpaper WorkerW have no valid sibling order.", host, null);

        IntPtr hostDpi = GetWindowDpiAwarenessContext(host);
        IntPtr childDpi = GetWindowDpiAwarenessContext(childHwnd);
        if (hostDpi == 0 || childDpi == 0 || AreDpiAwarenessContextsEqual(hostDpi, childDpi) == 0)
            return new(false, "The desktop host and child HWND must have matching DPI awareness contexts.", host, null);

        nint layeredHost = 0;
        try
        {
            using var dpi = new MonitorTopologyManager.PhysicalDpiScope();
            PixelRect bounds = MonitorTopologyManager.MapMonitorBounds(monitor.MonitorBounds, host);
            uint exStyle = ReadStyle(childHwnd, GwlExStyle);
            if (tree.IsRaisedDesktop)
            {
                layeredHost = NativeLayeredChildHost.Create(host, childDpi, (exStyle & WsExNoRedirectionBitmap) != 0);
                PositionWindow(layeredHost, bounds, SwpNoActivate | SwpNoZOrder);
            }

            AttachWindow(childHwnd, host, layeredHost, bounds, exStyle, raisedUnderlay ? tree : default);
            _attachments.Add(childHwnd, (mode, layeredHost));
            layeredHost = 0;
            return new(true, null, host, bounds);
        }
        catch (Win32Exception ex)
        {
            return new(false, ex.Message, host, null);
        }
        finally
        {
            NativeLayeredChildHost.Destroy(layeredHost);
        }
    }

    public bool IsAttached(CoupMode mode, nint childHwnd, DesktopTreeSnapshot tree) =>
        GetAttachedWindow(mode, childHwnd, tree.GetHostHwnd(mode), tree.IsRaisedDesktop) != 0;

    /// <summary>Updates an attached window's bounds without changing its Z order or activation.</summary>
    public bool UpdateBounds(CoupMode mode, MonitorInfo monitor, nint childHwnd, DesktopTreeSnapshot tree)
    {
        nint host = tree.GetHostHwnd(mode);
        nint window = GetAttachedWindow(mode, childHwnd, host, tree.IsRaisedDesktop);
        if (window == 0)
            return false;

        try
        {
            using var dpi = new MonitorTopologyManager.PhysicalDpiScope();
            PixelRect bounds = MonitorTopologyManager.MapMonitorBounds(monitor.MonitorBounds, host);
            const uint flags = SwpNoActivate | SwpNoZOrder;
            PositionWindow(window, bounds, flags);
            if (window != childHwnd)
                PositionWindow(childHwnd, ToLocalBounds(bounds), flags);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    public bool ReassertZOrder(CoupMode mode, nint childHwnd, DesktopTreeSnapshot tree)
    {
        nint window = GetAttachedWindow(mode, childHwnd, tree.GetHostHwnd(mode), tree.IsRaisedDesktop);
        if (window == 0)
            return false;

        bool raisedUnderlay = mode == CoupMode.WallpaperUnderlay && tree.IsRaisedDesktop;
        if (raisedUnderlay && !IsUnderlayInOrder(tree, 0))
            return false;

        nint insertAfter = raisedUnderlay ? tree.ShellDefViewHwnd : HwndTop;
        return SetWindowPos(window, insertAfter, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate) != 0 &&
            (!raisedUnderlay || IsUnderlayInOrder(tree, window));
    }

    /// <summary>Releases the attachment and any native wrapper after closing the canvas, on its UI thread.</summary>
    public void ReleaseHost(nint childHwnd)
    {
        if (_attachments.TryGetValue(childHwnd, out var attachment))
        {
            NativeLayeredChildHost.Destroy(attachment.Wrapper);
            _attachments.Remove(childHwnd);
        }
    }

    /// <summary>Dispose on the thread that attached the canvases.</summary>
    public void Dispose()
    {
        try
        {
            foreach (var attachment in _attachments.Values)
                NativeLayeredChildHost.Destroy(attachment.Wrapper);
            _attachments.Clear();
        }
        finally
        {
            _pump.Dispose();
        }
    }

    nint GetAttachedWindow(CoupMode mode, nint childHwnd, nint host, bool layered)
    {
        if (host == 0 || !_attachments.TryGetValue(childHwnd, out var attachment) ||
            attachment.Mode != mode || layered != (attachment.Wrapper != 0) || !IsOnOwningThread(childHwnd))
            return 0;

        nint window = childHwnd;
        if (layered)
        {
            window = attachment.Wrapper;
            if (GetAncestor(childHwnd, GaParent) != window)
                return 0;
        }
        return GetAncestor(window, GaParent) == host ? window : 0;
    }

    // Enumerate only Progman's direct children. Reaching WorkerW first means the requested slot is invalid.
    static bool IsUnderlayInOrder(DesktopTreeSnapshot tree, nint wrapper)
    {
        if (GetAncestor(tree.ShellDefViewHwnd, GaParent) != tree.ProgmanHwnd ||
            GetAncestor(tree.WorkerWHwnd, GaParent) != tree.ProgmanHwnd)
            return false;

        bool sawWrapper = wrapper == 0;
        for (nint sibling = tree.ShellDefViewHwnd; (sibling = FindWindowExW(tree.ProgmanHwnd, sibling, null, null)) != 0;)
        {
            if (sibling == tree.WorkerWHwnd)
                return sawWrapper;
            sawWrapper |= sibling == wrapper;
        }
        return false;
    }

    static bool IsOnOwningThread(nint hwnd) => GetWindowThreadProcessId(hwnd, out _) == GetCurrentThreadId();

    static void AttachWindow(nint childHwnd, nint host, nint layeredHost, PixelRect bounds, uint exStyle,
        DesktopTreeSnapshot underlayTree)
    {
        IntPtr previousParent = GetAncestor(childHwnd, GaParent);
        uint style = ReadStyle(childHwnd, GwlStyle);
        nint parent = layeredHost != 0 ? layeredHost : host;
        uint childStyle = (style & ~FrameStyles) | WsChild;
        uint childExStyle = (exStyle & ~(ExtendedFrameStyles | WsExAppWindow | WsExNoActivate)) | WsExToolWindow;
        bool styleChanged = false;
        bool exStyleChanged = false;
        bool reparented = false;

        try
        {
            if (childStyle != style)
            {
                WriteStyle(childHwnd, GwlStyle, childStyle);
                styleChanged = true;
            }
            if (childExStyle != exStyle)
            {
                WriteStyle(childHwnd, GwlExStyle, childExStyle);
                exStyleChanged = true;
            }
            if (previousParent != parent)
            {
                if (SetParent(childHwnd, parent) == 0)
                    ThrowOnLastError(nameof(SetParent));
                reparented = true;
            }

            PositionWindow(childHwnd, layeredHost == 0 ? bounds : ToLocalBounds(bounds),
                SwpNoActivate | SwpFrameChanged | SwpShowWindow);
            if (layeredHost != 0)
            {
                bool raisedUnderlay = underlayTree.ShellDefViewHwnd != 0;
                PositionWindow(layeredHost, bounds, SwpNoActivate | SwpNoMove | SwpNoSize | SwpShowWindow,
                    raisedUnderlay ? underlayTree.ShellDefViewHwnd : HwndTop);
                if (raisedUnderlay && !IsUnderlayInOrder(underlayTree, layeredHost))
                    throw new Win32Exception("The wallpaper host could not be placed between SHELLDLL_DefView and WorkerW.");
            }
        }
        catch (Win32Exception)
        {
            // Don't leave an unsuccessful attach with the new parent or frame styles.
            if (reparented)
                SetParent(childHwnd, previousParent == GetDesktopWindow() ? 0 : previousParent);
            if (styleChanged)
                SetWindowLongW(childHwnd, GwlStyle, style);
            if (exStyleChanged)
                SetWindowLongW(childHwnd, GwlExStyle, exStyle);
            if (styleChanged || exStyleChanged)
                SetWindowPos(childHwnd, 0, 0, 0, 0, 0, SwpNoActivate | SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder);
            throw;
        }
    }

    static PixelRect ToLocalBounds(PixelRect bounds) => new(0, 0, bounds.Width, bounds.Height);

    static void PositionWindow(nint hwnd, PixelRect bounds, uint flags, nint insertAfter = HwndTop)
    {
        if (SetWindowPos(hwnd, insertAfter, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    static uint ReadStyle(nint hwnd, int index)
    {
        uint value = GetWindowLongW(hwnd, index);
        if (value == 0)
            ThrowOnLastError(nameof(GetWindowLongW));
        return value;
    }

    static void WriteStyle(nint hwnd, int index, uint value)
    {
        if (SetWindowLongW(hwnd, index, value) == 0)
            ThrowOnLastError(nameof(SetWindowLongW));
    }

    static void ThrowOnLastError(string operation)
    {
        int error = Marshal.GetLastPInvokeError();
        if (error != 0)
            throw new Win32Exception(error, $"{operation}: {Marshal.GetPInvokeErrorMessage(error)}");
    }
}
