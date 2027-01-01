using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Sources;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class BlockExtractionTests {
    readonly PluginRegistry _registry = TestRegistry.CreateCore();

    [Fact]
    public void UndoAndRedoMoveTheSameOperationsBetweenParentsInOneStep() {
        var shape = _registry.Create<ShapeElement>();
        shape.CornerRadius = 37;
        var doc = TestRegistry.CreateDocument(_registry, root => root.Children.Add(shape));
        var add = _registry.Create<NumberDriver>();
        add.Mode = "add";
        add.Value = 4;
        var smooth = _registry.Create<SmoothDriver<double>>();
        var tail = _registry.Create<NumberDriver>();
        tail.Mode = "multiply";
        var stack = shape.Drivers.For("cornerRadius");
        stack.Operations = [add, smooth, tail];
        var original = stack.Operations;
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var block = SceneBlocks.Project(doc, _registry)[new(shape.Id)];
        var input = block.Inputs.Single(i => i.Id == "cornerRadius");
        var position = new BlockPosition(130, 182);
        edits.Edit(() => edits.Extract(block, input, 1, position));
        var node = Assert.Single(doc.Board.Nodes);
        Assert.Equal(position, doc.Board.Layout[new(node.Id)]);
        var output = Assert.Single(node.Outputs);
        Assert.Equal(37, output.Value.AsNumber());
        Assert.Equal(37, shape.CornerRadius);
        Assert.Empty(doc.Variables);
        var moved = output.Drivers.For("value");
        Assert.Collection(moved.Operations, d => Assert.Same(add, d), d => Assert.Same(smooth, d));
        var wire = Assert.IsType<VariableDriver>(stack.Operations[0]);
        Assert.Equal(output.Id, wire.VariableId);
        Assert.Equal(DriverValueKind.Number, wire.PortKind);
        Assert.Same(tail, stack.Operations[1]);

        session.History.Replay(false);
        Assert.False(session.History.CanUndo);
        Assert.True(doc.Board.IsEmpty);
        Assert.Empty(moved.Operations);
        Assert.Null(wire.Parent);
        Assert.Equal(original, stack.Operations);
        Assert.All(original, d => Assert.Same(stack, d.Parent));
        session.History.Replay(true);
        Assert.Same(node, Assert.Single(doc.Board.Nodes));
        Assert.Same(moved, add.Parent);
        Assert.Same(moved, smooth.Parent);
        Assert.Collection(stack.Operations, d => Assert.Same(wire, d), d => Assert.Same(tail, d));
    }

    [Fact]
    public void TypeChangingGroupReadsTheOriginalBaseAfterReopening() {
        var doc = TestRegistry.CreateDocument(_registry);
        var opacity = new OpacityModifier { Opacity = .8 };
        doc.Root.Modifiers.Add(opacity);
        var group = _registry.Create<GroupDriver>();
        var threshold = _registry.Create<ThresholdDriver>();
        group.Content.Operations = [threshold];
        var convert = _registry.Create<BoolToNumberDriver>();
        convert.WhenTrue = .35;
        var stack = opacity.Drivers.For("opacity");
        stack.Operations = [group, convert];
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var block = SceneBlocks.Project(doc, _registry)[new(opacity.Id)];
        edits.Edit(() => edits.Extract(block, block.Inputs.Single(i => i.Id == "opacity"), 0, default));
        var output = Assert.Single(doc.Board.Nodes).Outputs[0];
        var wire = Assert.IsType<VariableDriver>(stack.Operations[0]);
        Assert.Equal(DriverValueKind.Bool, wire.PortKind);
        Assert.Equal(output.Id, wire.VariableId);
        Assert.Same(convert, stack.Operations[1]);
        var codec = new SceneSerializer(_registry);
        var copy = codec.Deserialize(codec.Serialize(doc));
        var moved = copy.Board.Outputs.Single(v => v.Id == output.Id).Drivers.Get("value");
        var restored = Assert.IsType<GroupDriver>(moved.Last());
        Assert.Equal(group.Id, restored.Id);
        Assert.Equal(threshold.Id, Assert.Single(restored.Content.Operations).Id);
        using var reopened = SceneSession.CreateIsolated(copy, _registry, ScenePurpose.Editor);
        using var surface = reopened.CreateSurface();
        Assert.Equal(.35, surface.Root.Host.Child!.Opacity);
    }

    [Fact]
    public void ResourcePortKeepsTheCollectionConsumedByPlayback() {
        var doc = TestRegistry.CreateDocument(_registry);
        var media = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Media, null) };
        doc.Variables.Add(media);
        var collection = _registry.Create<ResourceCollectionDriver>();
        var sequence = _registry.Create<ResourceSequenceDriver>();
        var stack = media.Drivers.For("value");
        stack.Operations = [collection, sequence];
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var block = SceneBlocks.Project(doc, _registry)[new(media.Id)];
        edits.Edit(() => edits.Extract(block, media.CreateSlot(), 0, default));
        var output = Assert.Single(doc.Board.Outputs);
        Assert.Equal(ResourceConstraint.CollectionOf(MediaFiles.Visual), output.Value.Constraint);
        Assert.Same(collection, Assert.Single(output.Drivers.Get("value")));
        Assert.Same(sequence, stack.Operations[1]);
        Assert.Equal(MediaFiles.Media, media.Value.Constraint);
    }

    [Fact]
    public void InvalidRangesLocksAndForeignTargetsKeepRedoAndOwnership() {
        var shape = _registry.Create<ShapeElement>();
        var doc = TestRegistry.CreateDocument(_registry, root => root.Children.Add(shape));
        var op = _registry.Drivers["desuwa.core:hover"].Create();
        var stack = shape.Drivers.For("cornerRadius");
        stack.Operations = [op];
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var block = SceneBlocks.Project(doc, _registry)[new(shape.Id)];
        var input = block.Inputs.Single(i => i.Id == "cornerRadius");
        void Extract(SceneBlock target, int index) => edits.Edit(() => edits.Extract(target, input, index, default));
        Extract(block, 0);
        Assert.Equal(shape.Id, Assert.Single(doc.Board.Nodes).HostId);
        session.History.Replay(false);
        Assert.Throws<InvalidOperationException>(() => Extract(block, -1));
        Assert.Throws<InvalidOperationException>(() => Extract(block, 1));
        Assert.Throws<InvalidOperationException>(() => Extract(block with { Model = _registry.Create<ShapeElement>() }, 0));
        Assert.True(session.History.CanRedo);
        Assert.False(session.History.CanUndo);
        edits.Edit(() => shape.IsLocked = true);
        Assert.Throws<InvalidOperationException>(() => Extract(block, 0));
        session.History.Replay(false);
        Assert.False(shape.IsLocked);
        Assert.True(doc.Board.IsEmpty);
        Assert.Same(stack, op.Parent);
    }

    [Fact]
    public void IncompatibleResourcesAndOverriddenInputsRejectBeforeMovingDrivers() {
        var doc = TestRegistry.CreateDocument(_registry);
        var video = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Video, null) };
        var exposed = new SceneVariable { IsExposed = true };
        doc.Variables.Add(video);
        doc.Variables.Add(exposed);
        var image = _registry.Create<ImageSourceDriver>();
        video.Drivers.For("value").Operations = [image];
        var smooth = _registry.Create<SmoothDriver<double>>();
        exposed.Drivers.For("value").Operations = [smooth];
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        var edits = new BlockEdits(session);
        var blocks = SceneBlocks.Project(doc, _registry);
        foreach (var target in doc.Variables)
            Assert.Throws<InvalidOperationException>(() => edits.Edit(() => edits.Extract(blocks[new(target.Id)], target.CreateSlot(), 0, default)));
        Assert.False(session.History.CanUndo);
        Assert.True(doc.Board.IsEmpty);
        Assert.Same(video.Drivers.For("value"), image.Parent);
        Assert.Same(exposed.Drivers.For("value"), smooth.Parent);
    }
}
