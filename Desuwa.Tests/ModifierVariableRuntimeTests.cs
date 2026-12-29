using Avalonia.Controls;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

// Avalonia's visual property metadata cache cannot be populated on concurrent test threads.
[CollectionDefinition(nameof(ModifierVariableRuntimeTests), DisableParallelization = true)]
public sealed class ModifierRuntimeCollection;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class ModifierVariableRuntimeTests : IDisposable {
    readonly string _dir = Directory.CreateTempSubdirectory("desuwa-modifier-scope-").FullName;
    readonly Desuwa.Framework.Plugins.PluginRegistry _registry = TestRegistry.CreateCore();
    readonly ScopedAssetServices _services;

    public ModifierVariableRuntimeTests() => _services = new(null, new AssetLibrary(_dir, _registry), new PrefabLibrary(_dir, _registry));

    public void Dispose() {
        _services.Dispose();
        Directory.Delete(_dir, true);
    }

    sealed class PreviewTestPlugin : IPlugin {
        public string Id => "test.preview";
        public void Register(PluginBuilder builder) =>
            builder.Element<SdkTestElement>().View(static (element, _) => new TextBlock { Text = element.Title });
    }

    [Fact]
    public void PreviewRunsPluginViewsWithDrivenModifiersButSkipsDisabledSubtrees() {
        var loader = new PluginLoader();
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin(TimeProvider.System));
        loader.Load(new PreviewTestPlugin());
        var visible = new SdkTestElement { Title = "Visible" };
        var disabled = new ContainerElement { IsEnabled = false };
        var hidden = new SdkTestElement();
        disabled.Children.Add(hidden);
        var document = TestRegistry.CreateDocument(loader.Registry, root => {
            root.Children.Add(visible);
            root.Children.Add(disabled);
        });
        var opacity = new OpacityModifier();
        visible.Modifiers.Add(opacity);
        var variable = new SceneVariable { Value = DriverValue.FromNumber(.4) };
        document.Variables.Add(variable);
        opacity.Drivers.For("opacity").Operations = [new VariableDriver(variable.Id)];

        using var session = SceneSession.CreateIsolated(document, loader.Registry, ScenePurpose.Preview);
        using var surface = session.CreateSurface();
        var host = surface.FindHost(visible.Id)!;
        Assert.Equal("Visible", Assert.IsType<TextBlock>(host.View).Text);
        Assert.Equal(.4, host.Child!.Opacity);
        Assert.Null(surface.FindHost(disabled.Id)?.View);
        Assert.Null(surface.FindHost(hidden.Id));
        Assert.False(surface.IsHitTestVisible);
        Assert.Throws<InvalidOperationException>(() => session.SetEditing(true));
    }

    [Fact]
    public void DraftUsesLiveHostButKeepsVariablesAndStackPrivateUntilClosed() {
        var scene = TestRegistry.CreateDocument(_registry);
        var original = new OpacityModifier { Opacity = .7 };
        scene.Root.Modifiers.Add(original);
        using var session = SceneSession.CreateIsolated(scene, _registry, ScenePurpose.Editor, _services);
        using var surface = session.CreateSurface();
        using var mirror = session.CreateSurface();
        var host = surface.Root.Host;
        var view = host.View;
        var root = new ContainerElement();
        var draft = new ContainerElement();
        root.Children.Add(draft);
        var document = new SceneDocument(root);
        var member = new OpacityModifier { Opacity = .4 };
        draft.Modifiers.Add(member);
        using var editor = SceneSession.CreateIsolated(document, _registry, ScenePurpose.Editor, _services);
        using (var preview = editor.CreateModifierPreview(host, [original], draft)) {
            Assert.Equal(.4, host.Child!.Opacity);
            Assert.Equal(.7, mirror.Root.Host.Child!.Opacity);
            var variable = new SceneVariable { Value = DriverValue.FromNumber(.2) };
            document.Variables.Add(variable);
            member.Drivers.For("opacity").Operations = [new VariableDriver(variable.Id)];
            Assert.Equal(.2, host.Child.Opacity);
            Assert.Empty(scene.Variables);
            Assert.Same(original, Assert.Single(scene.Root.Modifiers));
            draft.Modifiers.Clear();
            Assert.Same(view, host.Child);
            draft.Modifiers.Add(member);
            Assert.Equal(.2, host.Child!.Opacity);
        }
        Assert.Same(view, host.View);
        Assert.Equal(.7, host.Child!.Opacity);
        original.Opacity = .6;
        Assert.Equal(.6, host.Child.Opacity);
    }

    [Fact]
    public void TwoInstancesResolveTheirOwnDagEvenWhenTheSceneHasTheSameVariableId() {
        var input = new SceneVariable { IsExposed = true, Value = DriverValue.FromNumber(.2) };
        var output = new SceneVariable();
        output.Drivers.For(SceneVariable.ValueTarget).Operations = [new VariableDriver(input.Id)];
        var opacity = new OpacityModifier();
        opacity.Drivers.For("opacity").Operations = [new VariableDriver(output.Id)];
        var master = new ModifierPrefabDocument(Guid.NewGuid(), "Fade", [opacity], []) { Variables = [output, input] };
        _services.GlobalPrefabs.Save(master);
        var scene = TestRegistry.CreateDocument(_registry);
        scene.Variables.Add(input);
        var first = new PrefabModifier { PrefabId = master.Id };
        var second = new PrefabModifier { PrefabId = master.Id };
        first.SetOverride(input.Id, DriverValue.FromNumber(.3));
        second.SetOverride(input.Id, DriverValue.FromNumber(.7));
        scene.Root.Modifiers.Add(first);
        scene.Root.Modifiers.Add(second);
        using var session = SceneSession.CreateIsolated(scene, _registry, sharedServices: _services);
        using var surface = session.CreateSurface();
        Decorator Outer() => Assert.IsAssignableFrom<Decorator>(surface.Root.Host.Child);
        Decorator Inner() => Assert.IsAssignableFrom<Decorator>(Outer().Child);
        session.VariableOverrides.Set(input.Id, DriverValue.FromNumber(.9));
        Assert.Equal(.3, Outer().Opacity);
        Assert.Equal(.7, Inner().Opacity);
        Assert.False(surface.TryGetVariableValue(output.Id, out _));
        first.RemoveOverride(input.Id);
        Assert.Equal(.2, Outer().Opacity);
        var operation = new VariableDriver(input.Id);
        var slot = PrefabParameters.SlotIdFor(input.Id);
        first.Drivers.For(slot).Operations = [operation];
        Assert.Equal(.9, Outer().Opacity);
        session.VariableOverrides.Set(input.Id, DriverValue.FromNumber(.4));
        Assert.Equal(.4, Outer().Opacity);
        Assert.Equal(.7, Inner().Opacity);
        surface.SetDriverBypass(first, slot, true);
        Assert.Equal(.2, Outer().Opacity);
        surface.SetDriverBypass(first, slot, false);
        first.IsEnabled = false;
        Assert.False(surface.TryGetDriverResult(first, operation.Id, out _));
        Assert.Equal(.7, Outer().Opacity);
        first.IsEnabled = true;
        Assert.Equal(.4, Outer().Opacity);
    }

    [Fact]
    public void InstanceDrivesVariableOperationFieldsButDoesNotDemandUnusedInputs() {
        var literal = _registry.Create<NumberDriver>();
        literal.Value = .1;
        var value = new SceneVariable();
        value.Drivers.For(SceneVariable.ValueTarget).Operations = [literal];
        var unused = new SceneVariable { IsExposed = true };
        var opacity = new OpacityModifier();
        opacity.Drivers.For("opacity").Operations = [new VariableDriver(value.Id)];
        var field = Guid.NewGuid();
        var master = new ModifierPrefabDocument(Guid.NewGuid(), "Field", [opacity],
            [new(field, "Amount", "", $"driver:{literal.Id:D}/field:value")]) { Variables = [value, unused] };
        _services.GlobalPrefabs.Save(master);
        var scene = TestRegistry.CreateDocument(_registry);
        var link = new PrefabModifier { PrefabId = master.Id };
        var drive = _registry.Create<NumberDriver>();
        drive.Value = .6;
        var dormant = _registry.Create<NumberDriver>();
        link.Drivers.For(PrefabParameters.SlotIdFor(field)).Operations = [drive];
        link.Drivers.For(PrefabParameters.SlotIdFor(unused.Id)).Operations = [dormant];
        scene.Root.Modifiers.Add(link);
        using var session = SceneSession.CreateIsolated(scene, _registry, sharedServices: _services);
        using var surface = session.CreateSurface();
        var wrapper = Assert.IsAssignableFrom<Decorator>(surface.Root.Host.Child);
        Assert.Equal(.6, wrapper.Opacity);
        Assert.False(surface.TryGetDriverResult(link, dormant.Id, out _));
        drive.Value = .8;
        Assert.Equal(.8, wrapper.Opacity);
        scene.Root.IsEnabled = false;
        drive.Value = .5;
        scene.Root.IsEnabled = true;
        Assert.Equal(.5, wrapper.Opacity);
        scene.Root.Modifiers.Remove(link);
        Assert.False(surface.TryGetDriverResult(link, drive.Id, out _));
    }
}
