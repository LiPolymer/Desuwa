using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class BlockCloneTests {
    static VariableDriver Wire(SceneVariable output) => new(output.Id) { PortKind = output.Kind };

    [Fact]
    public void DocumentCloneRemapsDetachedHostsPlacementsAndLayoutPaths() {
        var registry = TestRegistry.CreateCore();
        var source = TestRegistry.CreateDocument(registry);
        var root = (IContainer)source.Root;
        registry.SelectArrangement(root, registry[registry.Create<FreeArrangement>()]);
        var layout = root.Arrangement;
        var shape = registry.Create<ShapeElement>();
        var variable = new SceneVariable();
        source.Variables.Add(variable);
        var output = new SceneVariable();
        output.Drivers.For(SceneVariable.ValueTarget).Operations = [new VariableDriver(variable.Id)];
        var node = new SignalNode(Guid.NewGuid(), "hosted", [output], shape.Id);
        var placement = new FreePlacement { Left = 73 };
        placement.Drivers.For("left").Operations = [Wire(output)];
        var saved = new SavedPlacement(layout.Id, registry[layout].Id, placement);
        var modifier = registry.Create<OpacityModifier>();
        modifier.Drivers.For("opacity").Operations = [Wire(output)];
        source.Board = new() {
            Detached = [new(modifier, shape.Id, 0, []), new(shape, source.Root.Id, 3, [saved])],
            Nodes = [node],
            Layout = BlockBoard.Empty.Layout.Add(new(shape.Id, $"@{layout.Id:D}"), new(10, 15, true))
                .Add(new(node.Id), new(20, 25))
        };

        var copy = new CloneContext(registry).CloneDocument(source);
        var host = Assert.IsType<ShapeElement>(copy.Board.Detached[1].Model);
        var signal = Assert.Single(copy.Board.Nodes);
        var port = Assert.Single(signal.Outputs);
        Assert.NotEqual(shape.Id, host.Id);
        Assert.NotEqual(node.Id, signal.Id);
        Assert.NotEqual(output.Id, port.Id);
        Assert.Equal(host.Id, signal.HostId);
        Assert.Equal(Assert.Single(copy.Variables).Id, Assert.Single(port.Drivers.Get(SceneVariable.ValueTarget)).VariableId);
        Assert.Equal(host.Id, copy.Board.Detached[0].ParentId);
        Assert.Equal(port.Id, Assert.Single(copy.Board.Detached[0].Model.Drivers.Get("opacity")).VariableId);
        Assert.Equal(copy.Root.Id, copy.Board.Detached[1].ParentId);
        var restored = Assert.Single(copy.Board.Detached[1].Placements);
        Assert.Equal(((IContainer)copy.Root).Arrangement.Id, restored.LayoutId);
        Assert.NotSame(placement, restored.Value);
        Assert.Equal(73, Assert.IsType<FreePlacement>(restored.Value).Left);
        Assert.Equal(port.Id, Assert.Single(restored.Value.Drivers.Get("left")).VariableId);
        Assert.Equal(new BlockPosition(10, 15, true), copy.Board.Layout[new(host.Id, $"@{restored.LayoutId:D}")]);
        Assert.Equal(new BlockPosition(20, 25), copy.Board.Layout[new(signal.Id)]);
        Assert.Equal(output.Id, Assert.Single(placement.Drivers.Get("left")).VariableId);
    }

    [Fact]
    public void PrefabClosureTraversesVariablesAndAllSiblingOutputsAndUnpacksWithFreshIds() {
        var registry = TestRegistry.CreateCore();
        var card = registry.Create<ContainerElement>();
        var shape = registry.Create<ShapeElement>();
        card.Children.Add(shape);
        var source = TestRegistry.CreateDocument(registry, root => root.Children.Add(card));
        var input = new SceneVariable { Name = "input" };
        var bridge = new SceneVariable { Name = "bridge" };
        source.Variables.Add(input);
        source.Variables.Add(bridge);
        source.Variables.Add(new());
        var upstream = new SceneVariable();
        var value = new SceneVariable();
        var sibling = new SceneVariable();
        shape.Drivers.For("cornerRadius").Operations = [Wire(value)];
        value.Drivers.For(SceneVariable.ValueTarget).Operations = [new VariableDriver(bridge.Id)];
        bridge.Drivers.For(SceneVariable.ValueTarget).Operations = [Wire(upstream)];
        sibling.Drivers.For(SceneVariable.ValueTarget).Operations = [new VariableDriver(input.Id)];
        var local = new SignalNode(Guid.NewGuid(), "local", [value, sibling], shape.Id);
        var unused = new SignalNode(Guid.NewGuid(), "unused", [new()]);
        source.Board = new() {
            Nodes = [local, unused, new(Guid.NewGuid(), "upstream", [upstream])],
            Layout = BlockBoard.Empty.Layout.Add(new(unused.Id), new(5, 6)).Add(new(local.Id), new(7, 8))
        };
        var serializer = new PrefabSerializer(registry);
        var selected = serializer.ExtractContainerDocument(source, card);
        Assert.Equal([input.Id, bridge.Id], selected.Variables.Select(v => v.Id));
        Assert.Equal(["local", "upstream"], selected.Board.Nodes.Select(n => n.Name));
        Assert.Equal(local.Id, Assert.Single(selected.Board.Layout).Key.Owner);
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "card", selected);
        var restored = Assert.IsType<ElementPrefabDocument>(serializer.Deserialize(serializer.Serialize(prefab)));
        var (element, variables) = serializer.UnpackInto(restored, new Dictionary<Guid, ParameterValue>(), source);
        var child = Assert.Single(((IContainer)element).Children);
        var signal = source.Board.Nodes[^2];
        Assert.Equal(child.Id, signal.HostId);
        Assert.NotEqual(local.Id, signal.Id);
        Assert.Equal(new BlockPosition(7, 8), source.Board.Layout[new(signal.Id)]);
        Assert.Equal(signal.Outputs[0].Id, Assert.Single(child.Drivers.Get("cornerRadius")).VariableId);
        Assert.NotEqual(value.Id, signal.Outputs[0].Id);
        Assert.Equal(variables[1].Id, Assert.Single(signal.Outputs[0].Drivers.Get(SceneVariable.ValueTarget)).VariableId);
        Assert.Equal(variables[0].Id, Assert.Single(signal.Outputs[1].Drivers.Get(SceneVariable.ValueTarget)).VariableId);
        Assert.Equal(source.Board.Nodes[^1].Outputs[0].Id, Assert.Single(variables[1].Drivers.Get(SceneVariable.ValueTarget)).VariableId);
    }

    [Fact]
    public void SameSceneDuplicateSharesSignalButExternalHostCannotCrossPrefabBoundary() {
        var registry = TestRegistry.CreateCore();
        var card = registry.Create<ContainerElement>();
        var shape = registry.Create<ShapeElement>();
        card.Children.Add(shape);
        var source = TestRegistry.CreateDocument(registry, root => root.Children.Add(card));
        var port = new SceneVariable();
        shape.Drivers.For("cornerRadius").Operations = [Wire(port)];
        source.Board = new() {
            Nodes = [new(Guid.NewGuid(), "external", [port], source.Root.Id)],
            Layout = BlockBoard.Empty.Layout.Add(new(shape.Id), new(3, 5, true))
        };
        var copy = Assert.Single(new SceneSerializer(registry).DuplicateSiblings(source, [card]));
        var child = Assert.Single(((IContainer)copy).Children);
        Assert.Equal(port.Id, Assert.Single(child.Drivers.Get("cornerRadius")).VariableId);
        Assert.Equal(new BlockPosition(3, 5, true), source.Board.Layout[new(child.Id)]);
        Assert.Single(source.Board.Nodes);
        var serializer = new PrefabSerializer(registry);
        Assert.Throws<InvalidOperationException>(() => serializer.ExtractContainerDocument(source, card));
        var target = TestRegistry.CreateDocument(registry);
        var cloner = new CloneContext(registry) { TargetDocument = target };
        Assert.Throws<InvalidOperationException>(() => cloner.CloneSubtreeWithVariables(source, card));
        Assert.True(target.Board.IsEmpty);
    }

    [Fact]
    public void UnpackStagesDetachedContentAndKeepsParentPortOnIdCollision() {
        var registry = TestRegistry.CreateCore();
        var content = TestRegistry.CreateDocument(registry);
        var target = TestRegistry.CreateDocument(registry);
        var parentOutput = new SceneVariable();
        var local = new SceneVariable(parentOutput.Id);
        target.Board = new() { Nodes = [new(Guid.NewGuid(), "parent", [parentOutput])] };
        var variable = new SceneVariable { IsExposed = true };
        content.Variables.Add(variable);
        var shape = registry.Create<ShapeElement>();
        shape.Drivers.For("cornerRadius").Operations = [Wire(local)];
        content.Board = new() {
            Detached = [new(shape, content.Root.Id, 0, [])],
            Nodes = [new(Guid.NewGuid(), "local", [local], shape.Id)]
        };
        var instance = new PrefabElement();
        instance.Drivers.For(PrefabParameters.SlotIdFor(variable.Id)).Operations = [Wire(parentOutput)];
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "card", content);
        var staged = new PrefabSerializer(registry).PrepareUnpack(prefab, instance.Overrides, target, instance.Drivers);
        Assert.Single(target.Board.Nodes);
        Assert.Empty(target.Board.Detached);
        var block = Assert.Single(staged.Board.Detached);
        Assert.Equal(staged.Element.Id, block.ParentId);
        var node = Assert.Single(staged.Board.Nodes);
        Assert.Equal(Assert.IsType<ShapeElement>(block.Model).Id, node.HostId);
        var port = Assert.Single(node.Outputs);
        Assert.NotEqual(parentOutput.Id, port.Id);
        Assert.Equal(port.Id, Assert.Single(block.Model.Drivers.Get("cornerRadius")).VariableId);
        Assert.Equal(parentOutput.Id, Assert.Single(Assert.Single(staged.Variables).Drivers.Get(SceneVariable.ValueTarget)).VariableId);
    }

    [Fact]
    public void ReplacementRejectsConsumersOutsideHostSubtreeBeforeEditing() {
        var registry = TestRegistry.CreateCore();
        var host = registry.Create<ContainerElement>();
        var outside = registry.Create<ShapeElement>();
        var scene = TestRegistry.CreateDocument(registry, root => {
            root.Children.Add(host);
            root.Children.Add(outside);
        });
        var output = new SceneVariable();
        var node = new SignalNode(Guid.NewGuid(), "hosted", [output], host.Id);
        scene.Board = new() { Nodes = [node] };
        outside.Drivers.For("cornerRadius").Operations = [Wire(output)];
        Assert.Throws<InvalidOperationException>(() => BlockSelection.ForReplacement(scene, host, new PrefabElement(), registry));
        Assert.Same(node, Assert.Single(scene.Board.Nodes));
        outside.Drivers.For("cornerRadius").Operations = [];
        Assert.Empty(BlockSelection.ForReplacement(scene, host, new PrefabElement(), registry).Nodes);
    }

    [Fact]
    public void ModifierPrefabCannotCaptureScenePortThroughVariable() {
        var registry = TestRegistry.CreateCore();
        var scene = TestRegistry.CreateDocument(registry);
        var variable = new SceneVariable();
        var output = new SceneVariable();
        variable.Drivers.For(SceneVariable.ValueTarget).Operations = [Wire(output)];
        scene.Variables.Add(variable);
        scene.Board = new() { Nodes = [new(Guid.NewGuid(), "source", [output])] };
        var opacity = registry.Create<OpacityModifier>();
        opacity.Drivers.For("opacity").Operations = [new VariableDriver(variable.Id)];
        Assert.Throws<InvalidOperationException>(() => ModifierPrefabs.Extract("test", [opacity], [], registry, scene));
    }
}
