using Avalonia;
using Desuwa.Framework.Editing;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class TargetIndicatorTests {
    [Fact]
    public void SpotlightFollowsTheSameSubjectAndRetargetsFromVisibleBounds() {
        var cue = new TargetIndicator();
        var a = new Rect(10, 10, 80, 40);
        var b = new Rect(210, 110, 100, 50);
        Assert.Equal(a, cue.Spotlight("card", a, 0));
        Assert.Equal(b, cue.Spotlight("card", b, .02));
        Assert.Equal(b, cue.Spotlight("label", a, 1));
        var middle = cue.Spotlight("label", a, 1.06);
        Assert.InRange(middle.Left, a.Left + 1, b.Left - 1);
        Assert.Equal(middle, cue.Spotlight("label", a, 1.06));
        Assert.Equal(middle, cue.Spotlight("card", b, 1.06));
        Assert.Equal(b, cue.Spotlight("card", b, 1.4));
        Assert.False(cue.Moving);
    }

    [Fact]
    public void SeekingClearingOrDisablingMotionDoesNotResumeAnOldTransition() {
        var cue = new TargetIndicator();
        var a = new Rect(80, 60, 30, 30);
        var b = new Rect(10, 20, 90, 80);
        cue.Spotlight("a", a, 0);
        Assert.Equal(b, cue.Spotlight("b", b, 1, snap: true));
        Assert.Equal(b, cue.Spotlight("b", b, 1.02));
        Assert.False(cue.Moving);
        cue.Clear();
        Assert.False(cue.IsVisible);
        Assert.Equal(a, cue.Spotlight("a", a, 0));
        bool enabled = Motion.Enabled;
        try {
            Motion.SetEnabled(false);
            Assert.Equal(b, cue.Spotlight("b", b, .01));
            Assert.False(cue.Moving);
        } finally {
            Motion.SetEnabled(enabled);
        }
        Assert.Equal(b, cue.Spotlight("b", b, .02));
        cue.Insert(0, 10, 120);
        Assert.False(cue.IsHitTestVisible);
        cue.Clear();
        Assert.False(cue.IsVisible);
    }
}
