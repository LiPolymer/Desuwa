using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Desuwa.CorePlugin.Elements.SystemStats;

internal readonly record struct SystemStatsSnapshot(
    double CpuPercent,
    double MemoryPercent,
    double UsedMemoryGb,
    double TotalMemoryGb,
    int? BatteryPercent,
    bool IsCharging);

internal sealed class SystemStatsService : IDisposable {
    readonly DispatcherTimer _timer;
    Action<SystemStatsSnapshot>? _updated;
    ulong _prevIdle, _prevKernel, _prevUser;
    bool _hasPrevCpu;
    bool _disposed;

    public SystemStatsSnapshot Current { get; private set; }

    public event Action<SystemStatsSnapshot>? Updated {
        add {
            if (_disposed || value == null)
                return;
            bool first = _updated == null;
            _updated += value;
            if (first) {
                Sample();
                _timer.Start();
            }
        }
        remove {
            if (value == null)
                return;
            _updated -= value;
            if (_updated == null)
                _timer.Stop();
        }
    }

    public SystemStatsService() {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => Sample());
        _timer.Stop();
    }

    void Sample() {
        if (_disposed)
            return;

        double cpu = 0;
        double memPercent = 0, usedGb = 0, totalGb = 0;
        int? battery = null;
        bool charging = false;

        if (OperatingSystem.IsWindows()) {
            cpu = ReadCpuPercent();
            (memPercent, usedGb, totalGb) = ReadMemory();
            (battery, charging) = ReadBattery();
        }

        Current = new SystemStatsSnapshot(cpu, memPercent, usedGb, totalGb, battery, charging);
        _updated?.Invoke(Current);
    }

    double ReadCpuPercent() {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return Current.CpuPercent;
        var idle = ToUInt64(idleFt);
        var kernel = ToUInt64(kernelFt);
        var user = ToUInt64(userFt);

        if (!_hasPrevCpu) {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasPrevCpu = true;
            return 0;
        }

        var dIdle = idle - _prevIdle;
        var dKernel = kernel - _prevKernel;
        var dUser = user - _prevUser;
        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        var total = dKernel + dUser;
        if (total == 0)
            return 0;
        var busy = total > dIdle ? total - dIdle : 0;
        return Math.Clamp(busy * 100.0 / total, 0, 100);
    }

    static (double Percent, double UsedGb, double TotalGb) ReadMemory() {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
            return (0, 0, 0);
        const double gib = 1024.0 * 1024.0 * 1024.0;
        var total = status.TotalPhys / gib;
        var used = (status.TotalPhys - status.AvailPhys) / gib;
        var percent = Math.Clamp(used * 100.0 / total, 0, 100);
        return (percent, used, total);
    }

    static (int? Percent, bool Charging) ReadBattery() {
        if (!GetSystemPowerStatus(out var power))
            return (null, false);
        // 128 = No system battery; 255 = Unknown status
        if ((power.BatteryFlag & 128) != 0 || power.BatteryLifePercent > 100)
            return (null, false);
        return (power.BatteryLifePercent, power.ACLineStatus == 1 || (power.BatteryFlag & 8) != 0);
    }

    static ulong ToUInt64(FileTime ft) => ((ulong)ft.HighDateTime << 32) | ft.LowDateTime;

    public void Dispose() {
        _disposed = true;
        _timer.Stop();
        _updated = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileTime {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}
