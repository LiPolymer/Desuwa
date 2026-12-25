using Avalonia;
using Desuwa.Views;

namespace Desuwa.Tests;

public sealed class DisplayTopologyLayoutTests {
    [Fact]
    public void SingleMonitor_CentersProportionallyWithNoGapInset() {
        var rects = DisplayTopologyLayout.Arrange(
            [new Rect(0, 0, 1920, 1080)],
            new Size(500, 200));

        Assert.Single(rects);
        var r = rects[0];
        Assert.InRange(r.Height, 199.9, 200.1);
        Assert.InRange(r.Width / r.Height, 16.0 / 9.0 - 0.01, 16.0 / 9.0 + 0.01);
        Assert.InRange(r.Center.X, 249.9, 250.1);
        Assert.InRange(r.Center.Y, 99.9, 100.1);
    }

    [Fact]
    public void HeterogeneousSideBySide_PreservesRelativeOrderGapAndBounds() {
        var rects = DisplayTopologyLayout.Arrange(
            [new Rect(0, 280, 2560, 1600), new Rect(2560, 0, 3840, 2160)],
            new Size(600, 220));

        Assert.Equal(2, rects.Length);
        var left = rects[0];
        var right = rects[1];

        Assert.True(left.Right < right.Left, "Adjacent monitors should have a clear visual gap.");
        Assert.True(right.Width > left.Width);
        Assert.True(right.Height > left.Height);
        Assert.True(left.Top > right.Top, "Vertical offset of the shorter monitor should be preserved.");
        Assert.True(left.Left >= 0 && right.Right <= 600.01);
        Assert.True(right.Top >= 0 && right.Bottom <= 220.01);
    }

    [Fact]
    public void NegativeCoordinates_NormalizeIntoViewport() {
        var rects = DisplayTopologyLayout.Arrange(
            [new Rect(-1920, 0, 1920, 1080), new Rect(0, 0, 2560, 1440)],
            new Size(560, 200));

        Assert.Equal(2, rects.Length);
        Assert.True(rects[0].Left >= 0);
        Assert.True(rects[0].Right < rects[1].Left);
        Assert.True(rects[1].Right <= 560.01);
    }

    [Fact]
    public void PortraitAndLandscapeMixed_FitsInsideAvailableSizeWithoutOverlap() {
        var rects = DisplayTopologyLayout.Arrange(
            [new Rect(0, 0, 1080, 1920), new Rect(1080, 240, 2560, 1440)],
            new Size(520, 220));

        Assert.Equal(2, rects.Length);
        Assert.True(rects[0].Height > rects[0].Width, "Portrait screen should remain taller than wide.");
        Assert.True(rects[1].Width > rects[1].Height, "Landscape screen should remain wider than tall.");
        Assert.False(rects[0].Intersects(rects[1]));
        Assert.True(rects[0].Bottom <= 220.01 && rects[1].Right <= 520.01);
    }

    [Fact]
    public void DegenerateMonitorDimensions_FallbackSafelyWithoutNaN() {
        var rects = DisplayTopologyLayout.Arrange(
            [new Rect(0, 0, 0, -100)],
            new Size(400, 200));

        Assert.Single(rects);
        Assert.True(double.IsFinite(rects[0].Width) && rects[0].Width > 1);
        Assert.True(double.IsFinite(rects[0].Height) && rects[0].Height > 1);
    }
}
