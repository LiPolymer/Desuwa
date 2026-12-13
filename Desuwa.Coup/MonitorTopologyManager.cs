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
        EnumerationState state = new EnumerationState(QueryDisplayIdentities());
        GCHandle handle = GCHandle.Alloc(state);
        try
        {
            if (EnumDisplayMonitors(0, 0, &ReadMonitor, GCHandle.ToIntPtr(handle)) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            handle.Free();
        }

        return state.Monitors;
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
        string deviceName = ReadFixedString(info.DeviceName, 32);
        EnumerationState state = (EnumerationState)GCHandle.FromIntPtr(data).Target!;
        state.Identities.TryGetValue(deviceName, out DisplayIdentity identity);
        string persistentId = string.IsNullOrWhiteSpace(identity.PersistentId) ? deviceName : identity.PersistentId;
        string friendlyName = string.IsNullOrWhiteSpace(identity.FriendlyName) ? deviceName : identity.FriendlyName;
        double refreshRateHz = identity.RefreshRateHz is >= 15 and <= 1000 ? identity.RefreshRateHz : 60;
        state.Monitors.Add(new MonitorInfo(monitor, deviceName, (info.Flags & MonitorInfoPrimary) != 0,
            bounds, work, insets, dpi / 96d, persistentId, friendlyName, refreshRateHz));
        return 1;
    }

    static Dictionary<string, DisplayIdentity> QueryDisplayIdentities()
    {
        Dictionary<string, DisplayIdentity> identities = new Dictionary<string, DisplayIdentity>(StringComparer.OrdinalIgnoreCase);

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
                return identities;

            DisplayConfigPathInfo[] paths = new DisplayConfigPathInfo[pathCount];
            DisplayConfigModeInfo[] modes = new DisplayConfigModeInfo[Math.Max(1u, modeCount)];
            int status;
            fixed (DisplayConfigPathInfo* pPaths = paths)
            fixed (DisplayConfigModeInfo* pModes = modes)
            {
                status = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, pPaths, ref modeCount, pModes, 0);
            }

            if (status == ErrorInsufficientBuffer)
                continue;
            if (status != 0)
                return identities;

            int count = (int)Math.Min(pathCount, (uint)paths.Length);
            for (int i = 0; i < count; i++)
            {
                DisplayConfigPathInfo path = paths[i];
                DisplayConfigSourceDeviceName source = default;
                source.Header = new DisplayConfigDeviceInfoHeader
                {
                    Type = DisplayConfigDeviceInfoGetSourceName,
                    Size = (uint)sizeof(DisplayConfigSourceDeviceName),
                    AdapterId = path.SourceInfo.AdapterId,
                    Id = path.SourceInfo.Id,
                };
                if (DisplayConfigGetDeviceInfo(&source.Header) != 0)
                    continue;

                string sourceName = ReadFixedString(source.ViewGdiDeviceName, 32);
                if (string.IsNullOrWhiteSpace(sourceName))
                    continue;

                double refreshRateHz = NormalizeRefreshRate(path.TargetInfo.RefreshRate);

                DisplayConfigTargetDeviceName target = default;
                target.Header = new DisplayConfigDeviceInfoHeader
                {
                    Type = DisplayConfigDeviceInfoGetTargetName,
                    Size = (uint)sizeof(DisplayConfigTargetDeviceName),
                    AdapterId = path.TargetInfo.AdapterId,
                    Id = path.TargetInfo.Id,
                };
                string devicePath = string.Empty;
                string friendlyName = string.Empty;
                if (DisplayConfigGetDeviceInfo(&target.Header) == 0)
                {
                    devicePath = ReadFixedString(target.MonitorDevicePath, 128).Trim();
                    friendlyName = ReadFixedString(target.MonitorFriendlyDeviceName, 64).Trim();
                }

                if (identities.TryGetValue(sourceName, out DisplayIdentity existing))
                {
                    identities[sourceName] = new DisplayIdentity(
                        string.IsNullOrWhiteSpace(existing.PersistentId) ? devicePath : existing.PersistentId,
                        string.IsNullOrWhiteSpace(existing.FriendlyName) ? friendlyName : existing.FriendlyName,
                        existing.RefreshRateHz > 0 ? existing.RefreshRateHz : refreshRateHz);
                }
                else
                {
                    identities[sourceName] = new DisplayIdentity(devicePath, friendlyName, refreshRateHz);
                }
            }

            return identities;
        }

        return identities;
    }

    static double NormalizeRefreshRate(DisplayConfigRational rate)
    {
        if (rate.Denominator == 0)
            return 0;

        double hz = (double)rate.Numerator / rate.Denominator;
        return double.IsFinite(hz) && hz is >= 15 and <= 1000 ? hz : 0;
    }

    static string ReadFixedString(char* buffer, int capacity)
    {
        ReadOnlySpan<char> span = new ReadOnlySpan<char>(buffer, capacity);
        int length = span.IndexOf('\0');
        return length < 0 ? new string(span) : new string(span[..length]);
    }

    readonly record struct DisplayIdentity(string PersistentId, string FriendlyName, double RefreshRateHz);

    sealed class EnumerationState(Dictionary<string, DisplayIdentity> identities)
    {
        public Dictionary<string, DisplayIdentity> Identities { get; } = identities;
        public List<MonitorInfo> Monitors { get; } = [];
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
