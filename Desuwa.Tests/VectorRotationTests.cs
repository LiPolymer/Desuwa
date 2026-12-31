using Avalonia;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class VectorRotationTests {
    [Theory]
    [InlineData(0, 3, -4)]
    [InlineData(90, 4, 3)]
    [InlineData(-90, -4, -3)]
    [InlineData(450, 4, 3)]
    [InlineData(45, 4.949747468305833, -0.707106781186548)]
    public void PositiveDegreesRotateClockwiseInScreenCoordinates(double angle, double x, double y) {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var transform = new TransformModifier { RotationXY = new Vector(3, -4) };
        doc.Root.Modifiers.Add(transform);
        var rotate = registry.Create<VectorRotateDriver>();
        rotate.Angle = angle;
        transform.Drivers.For("rotationXY").Operations = [rotate];

        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(transform, rotate.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(x, result.Output.AsVector().X, 10);
        Assert.Equal(y, result.Output.AsVector().Y, 10);
    }

    [Fact]
    public void SwapPreservesSignsAndDrivenRotationFollowsAngleAfterRoundTrip() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var transform = new TransformModifier { RotationXY = new Vector(12, -5) };
        doc.Root.Modifiers.Add(transform);
        var angle = new SceneVariable { Value = DriverValue.FromNumber(-90) };
        doc.Variables.Add(angle);
        var rotate = registry.Create<VectorRotateDriver>();
        rotate.Angle = 30;
        rotate.Drivers.For("angle").Operations = [new VariableDriver(angle.Id)];
        transform.Drivers.For("rotationXY").Operations = [registry.Create<VectorSwapXYDriver>(), rotate];

        var serializer = new SceneSerializer(registry);
        var restored = serializer.Deserialize(serializer.Serialize(doc));
        var model = Assert.IsType<TransformModifier>(Assert.Single(restored.Root.Modifiers));
        var stack = model.Drivers.Get("rotationXY");
        using var session = SceneSession.CreateIsolated(restored, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Vector Output(int index) {
            Assert.True(surface.TryGetDriverResult(model, stack[index].Id, out var result));
            Assert.Null(result.Issue);
            return result.Output.AsVector();
        }

        Assert.Equal(new Vector(-5, 12), Output(0));
        Assert.Equal(new Vector(12, 5), Output(1));
        restored.Variables[0].Value = DriverValue.FromNumber(90);
        Assert.Equal(new Vector(-12, -5), Output(1));
        Assert.Equal(30, Assert.IsType<VectorRotateDriver>(stack[1]).Angle);
    }
}
