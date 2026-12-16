using System.Diagnostics;

namespace Desuwa.Media;

/// <summary>A shared, monotonic playback origin at normal speed.</summary>
public sealed class VideoSyncClock {
    readonly long _started = Stopwatch.GetTimestamp();

    public double ElapsedSeconds => ElapsedAt(Stopwatch.GetTimestamp());

    internal double ElapsedAt(long timestamp) => (timestamp - _started) / (double)Stopwatch.Frequency;
}
