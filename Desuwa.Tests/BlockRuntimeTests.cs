using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Sources;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class BlockRuntimeTests {
    sealed class CounterDriver : Driver { }
    sealed class Plugin : IPlugin {
        public string Id => "test.signals";
        public int Samples, Active, Releases;
        public void Register(PluginBuilder builder) {
            builder.Driver<CounterDriver>("meter").Catalog("Meter", "Test").Output(DriverValueKind.Number)
                .Activity(PresentationActivity.OnChange).Runtime((_, _) => new SampleRuntime(this));
            builder.Signal("pair", "Two meters", new("a", "First", "test.signals:meter"), new("b", "Second", "test.signals:meter"));
        }
        sealed class SampleRuntime(Plugin plugin) : IDriverRuntime {
            public void SetActive(bool active) => plugin.Active += active ? 1 : -1;
            public DriverValue Sample(in DriverSampleContext context, out bool needsMore) {
                plugin.Samples++;
                needsMore = false;
                return DriverValue.FromNumber(.4);
            }
            public void Dispose() => plugin.Releases++;
        }
    }

    readonly Plugin _plugin = new();
    readonly PluginRegistry _registry;
    readonly SceneDocument _doc;
    readonly SignalNode _node;
    readonly OpacityModifier _opacity = new() { Opacity = .8 };
    public BlockRuntimeTests() {
        var loader = new PluginLoader();
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin());
        loader.Load(_plugin);
        _registry = loader.Registry;
        _doc = TestRegistry.CreateDocument(_registry);
        _doc.Root.Modifiers.Add(_opacity);
        _node = _registry.Signals["test.signals:pair"].Create(_registry);
    }

    SceneBlock Block(Guid id) => SceneBlocks.Project(_doc, _registry)[new(id)];

    [Fact]
    public void SharedSmoothSamplesOnceAndInvalidConnectionsLeaveHistoryUntouched() {
        using var session = SceneSession.CreateIsolated(_doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var shared = _node.Outputs[0];
        shared.Drivers.For("value").Operations = shared.Drivers.Get("value").Add(_registry.Create<SmoothDriver<double>>());
        var other = new ContainerElement();
        var second = new OpacityModifier();
        other.Modifiers.Add(second);
        ((IContainer)_doc.Root).Children.Add(other);
        edits.Edit(() => edits.AddNode(_node, default));
        edits.Edit(() => edits.Connect(shared, Block(_opacity.Id), "opacity"));
        edits.Edit(() => edits.Connect(shared, Block(second.Id), "opacity"));
        using var surface = session.CreateSurface();
        int before = _plugin.Samples;
        shared.Value = DriverValue.FromNumber(.1);
        Assert.Equal(before + 1, _plugin.Samples);
        Assert.Equal(.4, surface.Root.Host.Child!.Opacity);
        Assert.Equal(.4, surface.FindHost(other.Id)!.Child!.Opacity);
        var v = new SceneVariable { Kind = DriverValueKind.Vector2 };
        var video = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Video, null) };
        var image = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Image, null) };
        edits.Edit(() => { _doc.Variables.Add(v); _doc.Variables.Add(video); _doc.Variables.Add(image); });
        Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Connect(video, Block(image.Id), "value")));
        Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Connect(v, Block(second.Id), "opacity")));
        Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Connect(shared, Block(shared.Id), "value")));
        session.History.Replay(false);
        Assert.Empty(_doc.Variables);
        Assert.Equal(shared.Id, Assert.Single(second.Drivers.Get("opacity")).VariableId);
    }

    [Fact]
    public void HoverNeedsAnExplicitOwnerAndSleepsWhenItLeavesTheScene() {
        var host = new ContainerElement();
        ((IContainer)_doc.Root).Children.Add(host);
        var output = SignalRegistration.CreateOutput(_registry.Drivers["desuwa.core:hover"], "悬停");
        var node = new SignalNode(Guid.NewGuid(), "悬停", [output]);
        using var session = SceneSession.CreateIsolated(_doc, _registry, ScenePurpose.Editor);
        var edit = new BlockEdits(session);
        Assert.Throws<InvalidOperationException>(() => edit.Edit(() => edit.AddNode(node, default)));
        edit.Edit(() => edit.AddNode(node with { HostId = host.Id }, default));
        edit.Edit(() => edit.Connect(output, Block(_opacity.Id), "opacity"));
        using var surface = session.CreateSurface();
        Assert.Equal(0, surface.Root.Host.Child!.Opacity);
        Assert.True(surface.NeedsPointerPreview);
        edit.Edit(() => edit.Move(Block(host.Id), null, 0));
        Assert.Equal(.8, surface.Root.Host.Child.Opacity);
        var wire = Assert.Single(_opacity.Drivers.Get("opacity"));
        Assert.True(surface.TryGetDriverResult(_opacity, wire.Id, out var result));
        Assert.Contains("休眠", result.Issue);
        edit.Edit(() => edit.Restore(Block(host.Id)));
        Assert.Equal(0, surface.Root.Host.Child.Opacity);
    }

    [Fact]
    public void LastConsumerReleasesSignalAndPauseDoesNotDestroyIt() {
        var child = new ContainerElement();
        var second = new OpacityModifier { Opacity = .75 };
        child.Modifiers.Add(second);
        ((IContainer)_doc.Root).Children.Add(child);
        using var session = SceneSession.CreateIsolated(_doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        using var surface = session.CreateSurface();
        edits.Edit(() => edits.AddNode(_node, default));
        Assert.Equal(0, _plugin.Samples);
        edits.Edit(() => edits.Connect(_node.Outputs[0], Block(_opacity.Id), "opacity"));
        edits.Edit(() => edits.Connect(_node.Outputs[0], Block(second.Id), "opacity"));
        surface.SetPaused(true);
        Assert.Equal(0, _plugin.Active);
        Assert.Equal(0, _plugin.Releases);
        surface.SetPaused(false);
        Assert.Equal(1, _plugin.Active);
        edits.Edit(() => BlockEdits.Disconnect(Block(_opacity.Id), "opacity"));
        Assert.Equal(.8, surface.Root.Host.Child!.Opacity);
        Assert.Equal(1, _plugin.Active);
        edits.Edit(() => edits.Move(Block(child.Id), null, 0));
        Assert.Equal(0, _plugin.Active);
        Assert.Equal(1, _plugin.Releases);
        edits.Edit(() => edits.Restore(Block(child.Id)));
        Assert.Equal(.4, surface.FindHost(child.Id)!.Child!.Opacity);
        edits.Edit(() => BlockEdits.Disconnect(Block(second.Id), "opacity"));
        Assert.Equal(.75, surface.FindHost(child.Id)!.Child!.Opacity);
        Assert.Equal(2, _plugin.Releases);
    }

    [Fact]
    public void BrokenWireNeverResolvesToAnUnrelatedOrdinaryVariable() {
        var v = new SceneVariable { Value = DriverValue.FromNumber(.1) };
        _doc.Variables.Add(v);
        var wire = new VariableDriver(v.Id) { PortKind = DriverValueKind.Number };
        _opacity.Drivers.For("opacity").Operations = [wire];
        using var session = SceneSession.CreateIsolated(_doc, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.Equal(.8, surface.Root.Host.Child!.Opacity);
        Assert.True(surface.TryGetDriverResult(_opacity, wire.Id, out var result));
        Assert.Contains("端口已缺失", result.Issue);
    }

    [Fact]
    public void LiveNodesJoinTheVariableDagWithoutEnteringTheVariableList() {
        var v = new SceneVariable { Value = DriverValue.FromNumber(.1) };
        _doc.Variables.Add(v);
        using var session = SceneSession.CreateIsolated(_doc, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        var edit = new BlockEdits(session);
        edit.Edit(() => edit.AddNode(_node, default));
        edit.Edit(() => edit.Connect(_node.Outputs[0], Block(v.Id), "value"));
        edit.Edit(() => edit.Connect(v, Block(_opacity.Id), "opacity"));
        Assert.Equal(.4, surface.Root.Host.Child!.Opacity);
        Assert.Single(_doc.Variables);
        Assert.Equal(1, _plugin.Active);
        Assert.True(surface.WouldCreateVariableCycle(_node.Outputs[0].Id, v.Id));
        edit.Edit(() => edit.Connect(_node.Outputs[1], Block(v.Id), "value"));
        Assert.Equal(1, _plugin.Active);
        Assert.Equal(1, _plugin.Releases);
        Assert.Equal(.4, surface.Root.Host.Child.Opacity);
    }
}
