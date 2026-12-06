using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Desuwa.Coup.Native;
using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

public static unsafe class MonitorTopologyManager
{
    public static IReadOnlyList<MonitorInfo> EnumerateMonitors()
    {
        using PhysicalDpiScope dpi = new PhysicalDpiScope();
        List<MonitorInfo> monitors = new List<MonitorInfo>();
        GCHandle state = GCHandle.Alloc(monitors);
        try
        {
            if (EnumDisplayMonitors(0, 0, &ReadMonitor, GCHandle.ToIntPtr(state)) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            state.Free();
        }

        return monitors;
    }

    public static PixelRect MapToHostClientRect(MonitorInfo monitor, nint hostHwnd)
    {
        using PhysicalDpiScope dpi = new PhysicalDpiScope();
        return MapMonitorBounds(monitor.MonitorBounds, hostHwnd);
    }

    internal static PixelRect MapMonitorBounds(PixelRect bounds, nint hostHwnd)
    {
        NativeRect mapped = new NativeRect(bounds);
        // A zero mapping offset is valid; the last error distinguishes it from failure.
        if (MapWindowPoints(0, hostHwnd, &mapped, 2) == 0 && Marshal.GetLastPInvokeError() is var error && error != 0)
            throw new Win32Exception(error);

        return mapped.ToPixelRect();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReadMonitor(nint monitor, nint hdc, NativeRect* rect, nint data)
    {
        MonitorInfoEx info = new MonitorInfoEx { Size = (uint)sizeof(MonitorInfoEx) };
        if (GetMonitorInfoW(monitor, ref info) == 0 || GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpi, out _) < 0)
            return 1;

        PixelRect bounds = info.Monitor.ToPixelRect();
        PixelRect work = info.WorkArea.ToPixelRect();
        PixelInsets insets = new PixelInsets(work.Left - bounds.Left, work.Top - bounds.Top,
                                             bounds.Right - work.Right, bounds.Bottom - work.Bottom);
        List<MonitorInfo> monitors = (List<MonitorInfo>)GCHandle.FromIntPtr(data).Target!;
        monitors.Add(new MonitorInfo(monitor, new string(info.DeviceName), (info.Flags & MonitorInfoPrimary) != 0,
            bounds, work, insets, dpi / 96d));
        return 1;
    }

    internal readonly ref struct PhysicalDpiScope
    {
        readonly nint _previous;

        public PhysicalDpiScope()
        {
            _previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
            if (_previous == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        public void Dispose() => SetThreadDpiAwarenessContext(_previous);
    }
}
