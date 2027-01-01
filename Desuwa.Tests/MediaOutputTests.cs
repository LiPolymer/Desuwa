using Desuwa.CorePlugin.Sources.MediaSession;
using Desuwa.Framework.Driving;

namespace Desuwa.Tests;

public sealed class MediaOutputTests {
    static readonly MediaSessionSnapshot Playing = MediaSessionSnapshot.Empty with {
        State = MediaPlaybackState.Playing,
        Position = TimeSpan.FromSeconds(2),
        Duration = TimeSpan.FromSeconds(10),
        PositionTimestamp = DateTimeOffset.UnixEpoch
    };

    [Theory]
    [InlineData(-5, .2, true)]
    [InlineData(3, .5, true)]
    [InlineData(8, 1, false)]
    [InlineData(15, 1, false)]
    public void ProgressClampsElapsedTimeAndStopsAtEnd(int seconds, double expected, bool animating) {
        var now = Playing.PositionTimestamp.AddSeconds(seconds);
        var result = MediaSignals.Progress(Playing, now, DriverValue.FromNumber(.7), out var needsMore);
        Assert.Equal(expected, result.AsNumber());
        Assert.Equal(animating, needsMore);
    }

    [Fact]
    public void PausedPositionDoesNotAdvance() {
        var paused = Playing with { State = MediaPlaybackState.Paused };
        var result = MediaSignals.Progress(paused, paused.PositionTimestamp.AddMinutes(1), default, out var needsMore);
        Assert.Equal(.2, result.AsNumber());
        Assert.False(needsMore);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, -1)]
    [InlineData(false, 10)]
    public void MissingTimelineOrSessionPreservesInputAndSleeps(bool active, int duration) {
        var snapshot = Playing with {
            State = active ? MediaPlaybackState.Playing : MediaPlaybackState.Idle,
            Duration = TimeSpan.FromSeconds(duration)
        };
        var input = DriverValue.FromNumber(.7);
        var result = MediaSignals.Progress(snapshot, snapshot.PositionTimestamp, input, out var needsMore);
        Assert.Equal(input, result);
        Assert.False(needsMore);
    }

    [Theory]
    [InlineData(null, "unknown")]
    [InlineData("  ", "unknown")]
    [InlineData("Artist", "Artist")]
    public void MetadataKeepsInputWhenMissing(string? value, string expected) {
        Assert.Equal(expected, MediaSignals.Text(value, DriverValue.FromString("unknown")).AsString());
    }
}
