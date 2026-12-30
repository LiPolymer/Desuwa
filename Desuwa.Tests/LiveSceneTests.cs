using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Driving;
using Desuwa.Editor;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class LiveSceneTests {
    [Fact]
    public void InterleavedFieldsRebaseButSameFieldAndHumanUndoAreProtected() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var opacity = new OpacityModifier { Opacity = .7 };
        doc.Root.Modifiers.Add(opacity);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var workspace = new EditorWorkspace(registry, session.History);
        using var live = new LiveScene(session, workspace, Guid.NewGuid());
        JsonObject Set(double value) => new() { ["op"] = "setField", ["target"] = opacity.Id.ToString(), ["field"] = "opacity", ["value"] = value };
        var initial = live.Revision;
        doc.Root.Name = "Human";
        live.Patch(initial, [Set(.3), new() { ["op"] = "setEnabled", ["target"] = opacity.Id.ToString(), ["value"] = false }]);
        Assert.Same(opacity, doc.Root.Modifiers.Single());
        Assert.Equal(.3, opacity.Opacity);
        Assert.False(opacity.IsEnabled);
        live.Replay(live.Revision, false);
        Assert.Equal(.7, opacity.Opacity);
        Assert.True(opacity.IsEnabled);
        Assert.Equal("Human", doc.Root.Name);
        live.Replay(live.Revision, true);
        long before = live.Revision;
        opacity.Opacity = .6;
        Assert.Contains("Conflict", Assert.Throws<ArgumentException>(() => live.Patch(before, [Set(.4)])).Message);
        Assert.Equal(.6, opacity.Opacity);
        Assert.Throws<InvalidOperationException>(() => live.Replay(live.Revision, false));
        workspace.Replay(false);
        Assert.Equal(.3, opacity.Opacity);
        using (workspace.BeginEdit()) Assert.Throws<InvalidOperationException>(() => live.Patch(live.Revision, [Set(.9)]));
    }

    [Fact]
    public void TransparentGroupPropagatesTheVectorInputToItsContent() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var vector = new SceneVariable { Kind = DriverValueKind.Vector2 };
        doc.Variables.Add(vector);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var workspace = new EditorWorkspace(registry, session.History);
        using var live = new LiveScene(session, workspace, Guid.NewGuid());
        var scale = new JsonObject { ["type"] = registry[typeof(ScaleDriver)].Id };
        var group = new JsonObject {
            ["type"] = registry[typeof(GroupDriver)].Id,
            ["stacks"] = new JsonObject { ["content"] = new JsonArray(scale) }
        };
        live.Patch(live.Revision, [new() {
            ["op"] = "setDriverStack", ["target"] = vector.Id.ToString(),
            ["field"] = "value", ["drivers"] = new JsonArray(group)
        }]);
        var operation = Assert.IsType<GroupDriver>(Assert.Single(vector.Drivers.Get("value")));
        Assert.IsType<ScaleDriver>(Assert.Single(operation.Content.Operations));
        workspace.Replay(false);
        Assert.Empty(vector.Drivers.Get("value"));
    }

    [Fact]
    public void ExactReplacementRejectsHumanEditsEvenWhenMatchRemainsUnique() {
        var registry = TestRegistry.CreateCore();
        var shader = new Desuwa.CorePlugin.Elements.SkiaShader.SkiaShaderElement { CustomSksl = "wave-.5" };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(shader));
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var workspace = new EditorWorkspace(registry, session.History);
        using var live = new LiveScene(session, workspace, Guid.NewGuid());
        var initial = live.Revision;
        JsonObject Edit(string find) => new() { ["op"] = "replaceText", ["target"] = shader.Id.ToString(),
            ["field"] = "customSksl", ["find"] = find, ["replace"] = "wave-.45" };
        shader.CustomSksl = "// updated by hand\nwave-.5";
        Assert.Contains("Conflict", Assert.Throws<ArgumentException>(() => live.Patch(initial, [Edit("wave-.5")])).Message);
        Assert.Contains("No exact match", Assert.Throws<ArgumentException>(() => live.Patch(live.Revision, [Edit("WAVE-.5")])).Message);
        Assert.Contains("Ambiguous", Assert.Throws<ArgumentException>(() => live.Patch(live.Revision, [Edit("a")])).Message);
        Assert.Equal("// updated by hand\nwave-.5", shader.CustomSksl);
        var revision = live.Revision;
        doc.Root.Name = "unrelated";
        live.Patch(revision, [Edit("wave-.5")]);
        Assert.Equal("// updated by hand\nwave-.45", shader.CustomSksl);
        Assert.Equal("unrelated", doc.Root.Name);
    }

    [Fact]
    public void FailedEditPreservesRedoAndLiveReferences() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var workspace = new EditorWorkspace(registry, session.History);
        using var live = new LiveScene(session, workspace, Guid.NewGuid());
        var before = doc.Root.Name;
        doc.Root.Name = "Saved redo";
        workspace.Replay(false);
        Assert.Throws<ArgumentException>(() => live.Patch(live.Revision, [
            new() { ["op"] = "rename", ["target"] = "root", ["name"] = "Partial" },
            new() { ["op"] = "remove", ["target"] = "root" } ]));
        Assert.Equal(before, doc.Root.Name);
        Assert.Throws<InvalidOperationException>(() => session.History.ApplyAtomic(Guid.NewGuid(), [], () => {
            doc.Root.Name = "Live failure";
            doc.Root.Modifiers.Add(new OpacityModifier());
            throw new InvalidOperationException();
        }));
        Assert.Empty(doc.Root.Modifiers);
        Assert.Equal(before, doc.Root.Name);
        workspace.Replay(true);
        Assert.Equal("Saved redo", doc.Root.Name);
    }
}
