using Desuwa.CorePlugin.Elements.Media;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class MediaTransitionTests {
    [Fact]
    public void DisabledTransitionKeepsSettingsAndRestoresIndependentDrivers() {
        var registry = TestRegistry.CreateCore();
        var media = new MediaElement();
        var document = TestRegistry.CreateDocument(registry, root => root.Children.Add(media));
        var variable = new SceneVariable { Name = "duration", Kind = DriverValueKind.Number, Value = DriverValue.FromNumber(.25) };
        document.Variables.Add(variable);
        var transition = media.Transition;
        transition.Kind = TransitionKind.ZoomFade;
        transition.Easing = TransitionEasing.Linear;
        transition.Duration = 1.8;
        transition.Scale = 1.3;
        transition.Direction = TransitionDirection.Down;
        var operation = new VariableDriver(variable.Id);
        transition.Drivers.For("duration").Operations = [operation];
        transition.Kind = TransitionKind.None;
        var codec = new SceneSerializer(registry);
        var restored = codec.Deserialize(codec.Serialize(document));
        var owner = Assert.IsType<MediaElement>(Assert.Single(((IContainer)restored.Root).Children));
        var copy = owner.Transition;
        Assert.Same(owner, copy.Owner);
        Assert.Equal(TransitionKind.None, copy.Kind);
        Assert.Equal(TransitionEasing.Linear, copy.Easing);
        Assert.Equal(TransitionDirection.Down, copy.Direction);
        Assert.Equal(1.3, copy.Scale);
        var scale = TestRegistry.FindField<double>(registry, typeof(MediaTransition), "scale");
        Assert.False(scale.Visible!(copy));
        copy.Kind = TransitionKind.ZoomFade;
        Assert.True(scale.Visible!(copy));
        using var session = SceneSession.CreateIsolated(restored, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(copy, operation.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(variable.Value, result.Output);
        Assert.Equal(1.8, copy.Duration);
    }
}
