using Avalonia;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;
using Desuwa.Ponder;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class TransformProjectionTests {
    [Theory]
    [InlineData(60, 0, 100, 25)]
    [InlineData(0, 60, 50, 50)]
    [InlineData(0, 180, -100, 50)]
    [InlineData(90, 0, 100, 0)]
    public void OrthographicProjectionShortensOnlyThePerpendicularAxis(double x, double y, double width, double height) {
        var model = new TransformModifier { RotationXY = new Vector(x, y), Perspective = 0 };
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        doc.Root.Modifiers.Add(model);
        using var session = SceneSession.CreateIsolated(doc, registry);
        using var surface = session.CreateSurface();
        var runtime = Assert.IsType<TransformRuntime>(surface.FindHost(doc.Root.Id)!.GetRuntime(model));
        var point = new Point(100, 50).Transform(runtime.RenderTransform!.Value);
        Assert.Equal(width, point.X, 4);
        Assert.Equal(height, point.Y, 4);
    }

    [Fact]
    public void DrivenPerspectiveSurvivesRoundTripResizeAndGizmoPreview() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var model = new TransformModifier { Origin = new Vector(0, .5), RotationXY = new Vector(10, -20), Perspective = .15 };
        doc.Root.Modifiers.Add(model);
        foreach (var (key, value) in new[] { ("rotationXY", DriverValue.FromVector(new Vector(0, 45))), ("perspective", DriverValue.FromNumber(1)) }) {
            var variable = new SceneVariable { Name = key, Kind = value.Kind, Value = value };
            doc.Variables.Add(variable);
            model.Drivers.For(key).Operations = [new VariableDriver(variable.Id)];
        }
        var serializer = new SceneSerializer(registry);
        doc = serializer.Deserialize(serializer.Serialize(doc));
        model = Assert.IsType<TransformModifier>(Assert.Single(doc.Root.Modifiers));
        Assert.Equal(new Vector(10, -20), model.RotationXY);
        Assert.Equal(.15, model.Perspective);
        using var session = SceneSession.CreateIsolated(doc, registry);
        using var surface = session.CreateSurface();
        var runtime = Assert.IsType<TransformRuntime>(surface.FindHost(doc.Root.Id)!.GetRuntime(model));
        SceneFrameCaptureTests.InstallScrollTemplate(surface);
        double previous = 0;
        foreach (double size in new[] { 300d, 3000d }) {
            surface.Measure(new Size(size, size));
            surface.Arrange(new Rect(0, 0, size, size));
            var matrix = runtime.RenderTransform!.Value;
            var left = new Point(0, size / 2).Transform(matrix);
            var right = new Point(size, size / 2).Transform(matrix);
            Assert.Equal(size / 2, left.Y, 3);
            Assert.True(Math.Abs(right.Y - left.Y) > size * .08);
            Assert.True(double.IsFinite(right.X) && right.X > 0);
            if (previous != 0) Assert.Equal(previous, right.X / size, 5);
            previous = right.X / size;
        }
        var before = runtime.RenderTransform!.Value;
        runtime.Preview(90, new Vector(1, 1), false, false, new Vector(30, 20), model.Origin);
        var original = new Point(300, 0).Transform(before);
        var projected = new Point(300, 0).Transform(runtime.RenderTransform.Value);
        Assert.Equal(30, projected.X, 3);
        Assert.Equal(20 + original.X, projected.Y, 3);
    }

    [Fact]
    public void SeekingHingeLessonRestoresPivotAndReplayClearsTilt() {
        var registry = TestRegistry.CreateCore();
        var runner = new PonderRunner(Assert.Single(registry[typeof(TransformModifier)].Ponders));
        runner.SeekToSection(3);
        var hinge = Assert.IsType<TransformModifier>(runner.InspectTarget);
        Assert.Equal(new Vector(0, .5), hinge.Origin);
        Assert.Equal(new Vector(0, 25), hinge.RotationXY);
        hinge.RotationXY = new Vector(99, 25);
        runner.Replay();
        var reset = Assert.IsType<TransformModifier>(runner.InspectTarget);
        Assert.Equal(default, reset.RotationXY);
        Assert.Equal(new Vector(.5, .5), reset.Origin);
    }
}
