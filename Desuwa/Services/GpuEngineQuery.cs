using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Desuwa.Services;

// PDH's English path is independent of the Windows display language. Engine
// instances can come and go with a decoder or a window, so keep a wildcard query.
internal sealed class GpuEngineQuery : IDisposable {
    const uint DoubleFormat = 0x200;
    const uint MoreData = 0x800007D2;
    readonly string _prefix = $"pid_{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}_";
    nint _query;
    readonly nint _counter;
    nint _buffer;
    uint _capacity;
    bool _primed;

    internal GpuEngineQuery() {
        if (!OperatingSystem.IsWindows() || PdhOpenQueryW(null, 0, out var query) != 0)
            return;
        _query = query;
        if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) != 0)
            Dispose();
    }

    internal (double? Busiest, double? Decode) Read() {
        if (_query == 0)
            return default;
        var previouslyPrimed = _primed;
        _primed = PdhCollectQueryData(_query) == 0;
        if (!previouslyPrimed || !_primed)
            return default;

        var bytes = _capacity;
        var result = PdhGetFormattedCounterArrayW(_counter, DoubleFormat, ref bytes, out var count, _buffer);
        if (result == MoreData && bytes > _capacity) {
            _buffer = _buffer == 0 ? Marshal.AllocHGlobal((nint)bytes) : Marshal.ReAllocHGlobal(_buffer, (nint)bytes);
            _capacity = bytes;
            result = PdhGetFormattedCounterArrayW(_counter, DoubleFormat, ref bytes, out count, _buffer);
        }
        if (result != 0)
            return default;

        double? busiest = null, decode = null;
        var stride = Marshal.SizeOf<CounterItem>();
        for (int i = 0; i < count; i++) {
            var item = Marshal.PtrToStructure<CounterItem>(_buffer + i * stride);
            // PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA are both usable.
            if (item.Value.Status > 1 || !double.IsFinite(item.Value.Percent) || !IsOurProcess(item.Name))
                continue;
            var percent = Math.Clamp(item.Value.Percent, 0, 100);
            busiest = Math.Max(busiest ?? 0, percent);
            var name = Marshal.PtrToStringUni(item.Name)!;
            if (name.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase))
                decode = Math.Max(decode ?? 0, percent);
        }
        return (busiest, decode);
    }

    // Don't allocate strings for every other process in the system.
    bool IsOurProcess(nint name) {
        for (int i = 0; i < _prefix.Length; i++) {
            if (Marshal.ReadInt16(name, i * 2) != _prefix[i])
                return false;
        }
        return true;
    }

    public void Dispose() {
        if (_query != 0)
            PdhCloseQuery(_query);
        Marshal.FreeHGlobal(_buffer);
        _query = _buffer = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem {
        public nint Name;
        public CounterValue Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterValue {
        public uint Status;
        public double Percent;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint PdhOpenQueryW(string? source, nuint context, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint PdhAddEnglishCounterW(nint query, string path, nuint context, out nint counter);
    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")]
    static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(nint query);
}
