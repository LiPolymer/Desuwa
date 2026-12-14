using System;
using System.Diagnostics;

namespace Desuwa.Services;

internal readonly record struct ProcessMetrics(double Seconds, double CpuPercent, double? GpuPercent,
    double? DecodePercent, long WorkingSet, long ManagedBytes, double AllocatedPerSecond, int Gen0, int Gen1, int Gen2);

// PDH can block while Windows loads providers. Create and sample off the UI thread.
internal sealed class ProcessSampler : IDisposable {
    readonly GpuEngineQuery _gpu = new();
    long _timestamp;
    TimeSpan _cpu;
    long _allocated;
    int _gen0, _gen1, _gen2;

    internal ProcessMetrics Sample() {
        var (gpu, decode) = _gpu.Read();
        var now = Stopwatch.GetTimestamp();
        var cpu = Environment.CpuUsage.TotalTime;
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var seconds = Stopwatch.GetElapsedTime(_timestamp, now).TotalSeconds;
        var metrics = _timestamp == 0 || seconds <= 0 ? default : new ProcessMetrics(seconds,
            Math.Clamp((cpu - _cpu).TotalSeconds / (Environment.ProcessorCount * seconds) * 100, 0, 100),
            gpu, decode, Environment.WorkingSet, GC.GetTotalMemory(false), (allocated - _allocated) / seconds,
            gen0 - _gen0, gen1 - _gen1, gen2 - _gen2);
        _timestamp = now;
        _cpu = cpu;
        _allocated = allocated;
        _gen0 = gen0;
        _gen1 = gen1;
        _gen2 = gen2;
        return metrics;
    }

    public void Dispose() => _gpu.Dispose();
}
