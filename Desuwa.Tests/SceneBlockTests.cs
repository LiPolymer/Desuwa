using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class SceneBlockTests {
    [Fact]
    public void RewireAndDeleteKeepOneSourceAndUndoWithoutReplacingTarget() {
        var registry = TestRegistry.CreateCore();
        var shape = registry.Create<ShapeElement>();
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(shape));
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var output = new SceneVariable { Value = DriverValue.FromNumber(22) };
        var other = new SceneVariable();
        doc.Variables.Add(other);
        var node = new SignalNode(Guid.NewGuid(), "共享", [output]);
        var target = SceneBlocks.Project(doc, registry)[new(shape.Id)];
        edits.Edit(() => edits.AddNode(node, default));
        edits.Edit(() => edits.Connect(other, target, "cornerRadius"));
        edits.Edit(() => edits.Connect(output, target, "cornerRadius"));
        Assert.Equal(output.Id, Assert.Single(shape.Drivers.Get("cornerRadius")).VariableId);
        edits.Edit(() => edits.DeleteNode(node));
        Assert.Empty(shape.Drivers.Get("cornerRadius"));
        session.History.Replay(false);
        Assert.Same(node, Assert.Single(doc.Board.Nodes));
        Assert.Equal(output.Id, Assert.Single(shape.Drivers.Get("cornerRadius")).VariableId);
        session.History.Replay(false);
        Assert.Equal(other.Id, Assert.Single(shape.Drivers.Get("cornerRadius")).VariableId);
    }

    [Fact]
    public void DetachRestoreAndCrossContainerMoveRetainPlacementAndHistory() {
        var registry = TestRegistry.CreateCore();
        var shape = registry.Create<ShapeElement>();
        var other = registry.Create<ContainerElement>();
        var transform = registry.Create<TransformModifier>();
        shape.Modifiers.Add(transform);
        var doc = TestRegistry.CreateDocument(registry, root => { root.Children.Add(shape); root.Children.Add(other); });
        var root = (IContainer)doc.Root;
        var original = ((FreeArrangement)root.Arrangement).GetPlacement(shape);
        original.Left = 81;
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        SceneBlock Block(Guid id) => SceneBlocks.Project(doc, registry)[new(id)];
        var foreign = (ContainerElement)TestRegistry.CreateDocument(registry).Root;
        Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Move(Block(shape.Id), foreign, 0)));
        Assert.False(session.History.CanUndo);
        edits.Edit(() => edits.Move(Block(shape.Id), doc.Root, 1));
        Assert.Same(shape, root.Children[1]);
        session.History.Replay(false);
        Assert.Same(shape, root.Children[0]);
        edits.Edit(() => edits.Move(Block(shape.Id), null, 0, new(250, 300)));
        Assert.Null(shape.Parent);
        Assert.Same(shape, Assert.Single(doc.Board.Detached).Model);
        var codec = new SceneSerializer(registry);
        var copy = codec.Deserialize(codec.Serialize(doc));
        using var reopened = SceneSession.CreateIsolated(copy, registry, ScenePurpose.Editor);
        var saved = new BlockEdits(reopened);
        saved.Edit(() => saved.Restore(SceneBlocks.Project(copy, registry)[new(shape.Id)]));
        var first = ((IContainer)copy.Root).Children[0];
        Assert.Equal(shape.Id, first.Id);
        Assert.Equal(81, ((FreeArrangement)first.Parent!.Arrangement).GetPlacement(first).Left);
        edits.Edit(() => edits.Move(Block(shape.Id), other, 0));
        Assert.Same(original, ((FreeArrangement)other.Arrangement).GetPlacement(shape));
        Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Move(Block(other.Id), other, 0)));
        session.History.Replay(false);
        Assert.Null(shape.Parent);
        session.History.Replay(false);
        Assert.Same(shape, root.Children[0]);
        Assert.Same(original, ((FreeArrangement)root.Arrangement).GetPlacement(shape));
        session.History.Replay(true);
        session.History.Replay(true);
        Assert.Same(other, shape.Parent);
        edits.Edit(() => edits.Move(Block(transform.Id), null, 0));
        Assert.Empty(shape.Modifiers);
        edits.Edit(() => edits.Restore(Block(transform.Id)));
        Assert.Same(transform, Assert.Single(shape.Modifiers));
        edits.Edit(() => edits.Duplicate(Block(shape.Id), new(10, 30)));
        var duplicate = Assert.IsType<ShapeElement>(Assert.Single(doc.Board.Detached).Model);
        Assert.NotEqual(shape.Id, duplicate.Id);
        edits.Edit(() => edits.Delete(Block(duplicate.Id)));
        Assert.Empty(doc.Board.Detached);
        session.History.Replay(false);
        Assert.Same(duplicate, Assert.Single(doc.Board.Detached).Model);
    }

    [Fact]
    public void StoragePreservesUnpluggedObjectsAndUnknownTypes() {
        var registry = TestRegistry.CreateCore();
        var codec = new SceneSerializer(registry);
        var doc = TestRegistry.CreateDocument(registry);
        var legacy = codec.Serialize(doc);
        Assert.Contains("\"schemaVersion\": 13", System.Text.Encoding.UTF8.GetString(legacy));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(legacy),
            System.Text.Json.Nodes.JsonNode.Parse(codec.Serialize(codec.Deserialize(legacy)))));
        var shape = registry.Create<ShapeElement>();
        var port = new SceneVariable { Name = "信号" };
        shape.Drivers.For("cornerRadius").Operations = [new VariableDriver(port.Id) { PortKind = port.Kind }];
        doc.Board = new() {
            Detached = [new(shape, doc.Root.Id, 0, [])],
            Nodes = [new(Guid.NewGuid(), "信号", [port])],
            Layout = BlockBoard.Empty.Layout.Add(new(shape.Id), new(30, 50, true))
        };
        var data = codec.Serialize(doc);
        Assert.Contains("\"schemaVersion\": 14", System.Text.Encoding.UTF8.GetString(data));
        var loader = new Desuwa.Framework.Plugins.PluginLoader();
        loader.Load(new Desuwa.Framework.Plugins.DesuwaFrameworkPlugin());
        var missingCodec = new SceneSerializer(loader.Registry);
        var missing = missingCodec.Deserialize(data);
        Assert.Contains(registry[shape].Id, missing.MissingTypes);
        var copy = codec.Deserialize(missingCodec.Serialize(missing));
        Assert.Empty(copy.Variables);
        Assert.Empty(((IContainer)copy.Root).Children);
        var saved = Assert.IsType<ShapeElement>(Assert.Single(copy.Board.Detached).Model);
        var wire = Assert.IsType<VariableDriver>(Assert.Single(saved.Drivers.Get("cornerRadius")));
        Assert.Equal(port.Kind, wire.PortKind);
        Assert.Equal(Assert.Single(copy.Board.Outputs).Id, wire.VariableId);
        Assert.Equal(new BlockPosition(30, 50, true), copy.Board.Layout[new(saved.Id)]);
    }

    [Fact]
    public void ProjectionUsesStableFieldPathsAndKeepsFixedChildrenAttached() {
        var registry = TestRegistry.CreateCore();
        var shape = registry.Create<ShapeElement>();
        var transform = registry.Create<TransformModifier>();
        shape.Modifiers.Add(transform);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(shape));
        var variable = new SceneVariable { Kind = DriverValueKind.Vector2 };
        doc.Variables.Add(variable);
        transform.Drivers.For("rotationXY").Operations = [new VariableDriver(variable.Id)];
        var blocks = SceneBlocks.Project(doc, registry);
        var fill = blocks.Values.Single(b => b.Model == shape.FillModel);
        Assert.False(fill.Removable);
        Assert.Equal(new BlockId(shape.Id), fill.Parent);
        Assert.Contains(blocks[new(transform.Id)].Inputs, s => s.Id == "rotationXY" && s.Kind == variable.Kind);
        Assert.False(blocks[new(doc.Root.Id)].Removable);
        Assert.Equal(variable.Kind, blocks[new(variable.Id)].Output);
        var codec = new SceneSerializer(registry);
        var copy = SceneBlocks.Project(codec.Deserialize(codec.Serialize(doc)), registry);
        Assert.True(blocks.Keys.ToHashSet().SetEquals(copy.Keys));
    }
}
