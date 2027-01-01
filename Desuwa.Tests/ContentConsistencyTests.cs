using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public class ContentConsistencyTests {
    [Fact]
    public void ClonePreservesStopAndVariableDriverParametersAndUnresolvedDeclarations() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var bg = new BackgroundModifier { Brush = new LinearSpec(
            [new ColorStop(0, Colors.Red, Guid.NewGuid()), new ColorStop(1, Colors.Blue, Guid.NewGuid())],
            new Point(0, 0), new Point(1, 1)) };
        doc.Root.Modifiers.Add(bg);
        var stop = bg.BrushModel.Stops.Items[0];
        var variable = new SceneVariable { IsExposed = true };
        var literal = registry.Create<NumberDriver>();
        variable.Drivers.For(SceneVariable.ValueTarget).Operations = [literal];
        doc.Variables.Add(variable);
        stop.Drivers.For("offset").Operations = [new VariableDriver(variable.Id)];
        var candidates = ParameterCatalog.Candidates(doc, registry);
        doc.Parameters = [
            new(Guid.NewGuid(), "stop", "", candidates.Single(c => c.Model == stop && c.Field?.Id == "offset").Target),
            new(Guid.NewGuid(), "literal", "", candidates.Single(c => c.Model == literal && c.Field?.Id == "value").Target),
            new(variable.Id, "variable", "", $"variable:{variable.Id:D}"),
            new(Guid.NewGuid(), "repair", "", $"element:{doc.Root.Id:D}/field:unavailable")
        ];
        var clone = new CloneContext(registry).CloneDocument(doc);
        var serializer = new SceneSerializer(registry);
        var saved = serializer.Deserialize(serializer.Serialize(clone));
        var parameters = ParameterCatalog.Resolve(saved, registry);
        var newStop = parameters.Single(p => p.Name == "stop").Source.Model;
        Assert.NotEqual(stop.Id, Assert.IsAssignableFrom<OwnedModel>(newStop).Id);
        Assert.NotEqual(literal.Id, Assert.IsType<NumberDriver>(parameters.Single(p => p.Name == "literal").Source.Model).Id);
        var newVariable = Assert.Single(saved.Variables);
        Assert.NotEqual(variable.Id, newVariable.Id);
        Assert.Equal(newVariable.Id, parameters.Single(p => p.Name == "variable").Id);
        Assert.Equal(newVariable.Id, Assert.Single(newStop.Drivers.Get("offset")).VariableId);
        Assert.Equal($"element:{saved.Root.Id:D}/field:unavailable", saved.Parameters.Single(p => p.Name == "repair").Target);
    }

    [Fact]
    public void MissingPluginAndExtensionsSurviveDocumentClone() {
        var registry = TestRegistry.CreateCore();
        var serializer = new SceneSerializer(registry);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(new MediaElement()));
        var json = JsonNode.Parse(serializer.Serialize(doc))!;
        json["extra"] = 23;
        var child = json["root"]!["children"]![0]!;
        child["type"] = "other:unavailable";
        child["state"] = new JsonObject { ["unknown"] = "kept" };
        var copy = new CloneContext(registry).CloneDocument(serializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(json)));
        Assert.Contains("other:unavailable", copy.MissingTypes);
        var result = JsonNode.Parse(serializer.Serialize(copy))!;
        Assert.Equal(23, result["extra"]!.GetValue<int>());
        Assert.Equal("kept", result["root"]!["children"]![0]!["state"]!["unknown"]!.GetValue<string>());
    }

    [Fact]
    public void DriverRootIncludesContainersAndNestedParameterStacksOnce() {
        var registry = TestRegistry.CreateCore();
        var group = registry.Create<GroupDriver>();
        var literal = registry.Create<NumberDriver>();
        var id = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        literal.Drivers.For("value").Operations = [new VariableDriver(id)];
        group.Content.Operations = [literal];
        var clone = new CloneContext(registry) { ExternalIdRemap = key => key == id ? replacement : null }.Clone(group);
        var references = new List<ContentReferenceHit>();
        ContentGraph.VisitReferences(clone, registry, references.Add);
        Assert.Equal(replacement, Assert.Single(references).Reference.TargetId);
        Assert.Equal(id, Assert.Single(ContentGraph.CollectVariableIds(group, registry)));
    }

    [Fact]
    public void OverridesExposeEditableNestedFilesAndRemapWithoutTouchingTheTemplate() {
        var registry = TestRegistry.CreateCore();
        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(prefab));
        var before = new AssetId(Guid.NewGuid());
        var after = new AssetId(Guid.NewGuid());
        var key = Guid.NewGuid();
        prefab.SetOverride(key, ParameterValue.FromJson(new JsonObject {
            ["nested"] = new JsonArray(FileReference.Encode(new FileReference.Managed(before, ".png")),
                FileReference.Encode(new FileReference.External("cover.png"))),
            ["asset"] = before.Write(), ["opaque"] = before.ToString()
        }));
        var clone = new CloneContext(registry) {
            ExternalIdRemap = id => id == before.Value ? after.Value : null,
            FileRemap = file => file is FileReference.External ? new FileReference.External("moved.png") : file
        }.CloneDocument(doc);
        Assert.Equal(before, Assert.Single(ContentGraph.CollectAssetIds(doc, registry)));
        Assert.Equal(after, Assert.Single(ContentGraph.CollectAssetIds(clone, registry)));
        var slots = 0;
        registry.VisitFiles(clone, slot => {
            slots++;
            if (slot.Value is FileReference.External external) {
                Assert.Equal("moved.png", external.Path);
                slot.Set(new FileReference.Managed(after, ".png"));
            }
        });
        Assert.Equal(2, slots);
        var instance = Assert.IsType<PrefabElement>(Assert.Single(((ContainerElement)clone.Root).Children));
        var snapshot = instance.Overrides[key].ReadJsonObject();
        Assert.Equal(before.ToString(), snapshot["opaque"]!.GetValue<string>());
        Assert.Equal(new FileReference.Managed(after, ".png"), FileReference.Decode(snapshot["nested"]![1]));
    }

    [Fact]
    public void ImageDescriptorUsesTypedResourcesAndRejectsArbitraryJson() {
        var registry = TestRegistry.CreateCore();
        var image = new MediaElement();
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(image));
        doc.Parameters = [new(Guid.NewGuid(), "image", "", $"element:{image.Id:D}/field:source")];
        var parameter = Assert.Single(ParameterCatalog.Resolve(doc, registry));
        Assert.Equal(DriverValueKind.Resource, parameter.Descriptor.SignalKind);
        var file = new FileReference.External("cover.png");
        Assert.False(parameter.Accepts(ParameterValue.FromJson(new JsonObject { ["source"] = FileReference.Encode(file) })));
        parameter.SetDefault(parameter.EncodeFromObject(file));
        Assert.Equal(file, image.Source);
        Assert.Equal(file, parameter.DecodeToObject(parameter.EncodeFromObject(file)));
    }

    [Fact]
    public void ThrowingSetterRestoresMixedValuesAndClosesGestureWithoutHistory() {
        var registry = TestRegistry.CreateCore();
        var first = new OpacityModifier { Opacity = .2 };
        var second = new OpacityModifier { Opacity = .4 };
        var doc = TestRegistry.CreateDocument(registry);
        doc.Root.Modifiers.Add(first);
        doc.Root.Modifiers.Add(second);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        var field = TestRegistry.FindField<double>(registry, typeof(OpacityModifier), "opacity");
        using var binding = new MultiBinding<double>([first, second], field, new TestRegistry.TestEditSession(session.History, () => []));
        second.PropertyChanged += (_, _) => { if (second.Opacity == .9) throw new InvalidOperationException("rejected"); };
        binding.BeginEdit();
        binding.Set(.6);
        Assert.Throws<InvalidOperationException>(() => binding.Set(.9));
        Assert.Equal(.2, first.Opacity);
        Assert.Equal(.4, second.Opacity);
        Assert.False(session.History.CanUndo);
        binding.Set(.5);
        Assert.True(session.History.CanUndo);
    }

    [Fact]
    public void EditorKeysAreIsolatedAndCannotBeOverwritten() {
        var key = new PropertyEditorKey<double>();
        EditorRegistry.Register(key, (_, _) => throw new InvalidOperationException("first"));
        Assert.Throws<ArgumentException>(() => EditorRegistry.Register(key, (_, _) => throw new Exception()));
        var second = new PropertyEditorKey<double>();
        EditorRegistry.Register(second, (_, _) => throw new InvalidOperationException("second"));
        using var binding = new ModelField<double>("test", "Test", Properties.Number.WithEditorKey(key).WithUnit("px"), 0).CreatePreviewBinding(1d);
        Assert.Equal("first", Assert.Throws<InvalidOperationException>(() => EditorRegistry.Create(binding, new())).Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(SceneSerializer.CurrentVersion + 1)]
    public void UnsupportedScenesCannotBeOpenedForWriting(int version) {
        var registry = TestRegistry.CreateCore();
        var serializer = new SceneSerializer(registry);
        var json = JsonNode.Parse(serializer.Serialize(TestRegistry.CreateDocument(registry)))!;
        json["schemaVersion"] = version;
        var error = Assert.Throws<UnsupportedSceneVersionException>(() =>
            serializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(json)));
        Assert.Equal(version, error.Version);
        if (version < SceneSerializer.CurrentVersion) Assert.Null(error.Preview);
        else Assert.NotNull(error.Preview);
    }
}
