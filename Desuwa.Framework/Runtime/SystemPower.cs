using System.Runtime.InteropServices;

namespace Desuwa.Framework.Runtime;

/// <summary>Host-wide power sample. Unknown supply and unavailable battery levels are null.</summary>
public sealed record SystemPower(bool? IsOnBattery, int? BatteryPercent, bool IsCharging) {
    static readonly Lock Gate = new();
    static readonly SystemPower Unknown = new(null, null, false);
    static SystemPower? _sample;
    static long _expires;

    /// <summary>Sampled on demand at most once per second, without a background timer.</summary>
    public static SystemPower Current {
        get {
            lock (Gate) {
                long now = Environment.TickCount64;
                if (_sample != null && now < _expires) return _sample;
                _expires = now + 1000;
                return _sample = OperatingSystem.IsWindows() && GetSystemPowerStatus(out var s)
                    ? FromStatus(s.Line, s.Flags, s.Percent) : Unknown;
            }
        }
    }

    internal static SystemPower FromStatus(byte line, byte flags, byte percent) {
        bool hasBattery = (flags & 128) == 0;
        return new(line switch { 0 => true, 1 => false, _ => null },
            hasBattery && percent <= 100 ? percent : null, hasBattery && (flags & 8) != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus {
        public byte Line, Flags, Percent, SystemStatus;
        public uint Lifetime, FullLifetime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out PowerStatus status);
}
