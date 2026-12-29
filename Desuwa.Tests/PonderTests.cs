using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.Framework.Editing;

namespace Desuwa.Tests;

public class PonderTests {
    [Fact]
    public void ExerciseUsesBoundValueAndReplaysOnDetachedModel() {
        var field = ShapeElement.CornerRadiusField;
        var lesson = new Ponder<ShapeElement>(() => new ShapeElement())
            .Show(field, 0d, "直角")
            .Try(field, x => x >= 32, "胶囊")
            .Show(ShapeElement.StrokeThicknessField, 2d, "描边");
        using var run = lesson.Start();
        Assert.Equal(0d, run.Model.CornerRadius);
        Assert.True(run.Next());
        Assert.False(run.Next());
        var exercise = run.Binding;
        exercise.SetObject(32d);
        Assert.True(run.Next());
        exercise.SetObject(1d);
        Assert.Equal(32d, run.Model.CornerRadius);
        Assert.Equal(2d, run.Model.StrokeThickness);
        Assert.False(run.Next());
        var previous = run.Model;
        run.Replay();
        Assert.NotSame(previous, run.Model);
        Assert.Equal(0, run.Index);
        Assert.Equal(0d, run.Model.CornerRadius);
    }

    [Fact]
    public void EmptyLessonIsRejected() =>
        Assert.Throws<InvalidOperationException>(() => new Ponder<ShapeElement>(() => new ShapeElement()).Start());
}
