using System.Text.Json;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class ResourceReferenceTests {
    [Fact]
    public void PublicationKeepsImmutableBytesAndSeparateReadersOutOfSceneData() {
        byte[] bytes = [1, 2, 3];
        var first = ResourceReference.Publish(ResourceType.Image, bytes, "cover");
        bytes[0] = 9;
        var second = ResourceReference.Publish(ResourceType.Image, bytes, "cover");
        Assert.NotEqual(first, second);
        var open = first.ResolveReader(null)!;
        using var a = open();
        using var b = open();
        Assert.False(a.CanWrite);
        Assert.Equal(1, a.ReadByte());
        Assert.Equal(2, a.ReadByte());
        Assert.Equal(1, b.ReadByte());
        using var replacement = second.ResolveReader(null)!();
        Assert.Equal(9, replacement.ReadByte());
        Assert.Throws<ArgumentException>(() => DriverValue.FromResource(ResourceType.Video, first));
        Assert.Throws<JsonException>(() => DriverCodec.EncodeOverride(DriverValue.FromResource(ResourceType.Image, first)));
    }

    [Fact]
    public void ResourceVariablesAndOverridesParticipateInRoundTripCloneAndRelink() {
        var registry = TestRegistry.CreateCore();
        var original = new FileReference.Managed(new AssetId(Guid.NewGuid()), ".png");
        var variable = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(ResourceType.Image, original), IsExposed = true };
        var image = new ImageElement();
        image.Drivers.For("source").Operations = [new VariableDriver(variable.Id)];
        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        prefab.SetOverride(Guid.NewGuid(), variable.Value);
        var doc = TestRegistry.CreateDocument(registry, root => { root.Children.Add(image); root.Children.Add(prefab); });
        doc.Variables.Add(variable);
        var serializer = new SceneSerializer(registry);
        var restored = serializer.Deserialize(serializer.Serialize(doc));
        Assert.Equal(variable.Value, Assert.Single(restored.Variables).Value);
        var files = new List<FileReference>();
        ContentGraph.VisitReferences(restored, registry, hit => { if (hit.Reference.File is { } file) files.Add(file); });
        Assert.Equal(new FileReference[] { original, original }, files);
        var replacement = new FileReference.External("other.png");
        var clone = new CloneContext(registry) { FileRemap = _ => replacement }.CloneDocument(restored);
        Assert.Equal(replacement, Assert.Single(clone.Variables).Value.AsResource());
        int linked = 0;
        registry.VisitFiles(clone, slot => {
            if (slot.Value == null) return;
            Assert.Equal(replacement, slot.Value);
            slot.Set(original);
            linked++;
        });
        Assert.Equal(2, linked);
        Assert.Equal(original, Assert.Single(clone.Variables).Value.AsResource());
        var parameter = Assert.Single(ParameterCatalog.Resolve(clone, registry));
        Assert.True(parameter.Accepts(DriverValue.FromResource(ResourceType.Image, null)));
        Assert.False(parameter.Accepts(DriverValue.FromResource(ResourceType.Video, null)));
        Assert.False(parameter.Accepts(DriverValue.FromResource(ResourceType.Image, new FileReference.External("bad.mp4"))));
    }

    [Fact]
    public void ConditionalResourceSwitchesWithoutOverwritingBaseAndRejectsWrongMediaType() {
        var registry = TestRegistry.CreateCore();
        var fallback = new FileReference.External("fallback.png");
        var alternate = new FileReference.External("alternate.png");
        var image = new ImageElement { Source = fallback };
        var video = new VideoElement { Source = new FileReference.External("clip.mp4") };
        var flag = new SceneVariable { Kind = DriverValueKind.Bool };
        var select = registry.Create<ConditionalDriver<ResourceReference>>();
        select.Condition.Operations = [new VariableDriver(flag.Id)];
        var literal = registry.Create<ImageSourceDriver>();
        literal.Source = alternate;
        select.Then.Operations = [literal];
        image.Drivers.For("source").Operations = [select];
        var wrong = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(ResourceType.Image, alternate) };
        var read = new VariableDriver(wrong.Id);
        video.Drivers.For("source").Operations = [read];
        var doc = TestRegistry.CreateDocument(registry, root => { root.Children.Add(image); root.Children.Add(video); });
        doc.Variables.Add(flag);
        doc.Variables.Add(wrong);
        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        DriverResult Result(ImageElement owner) {
            Assert.True(surface.TryGetDriverResult(owner, select.Id, out var result));
            return result;
        }
        Assert.Equal(fallback, Result(image).Output.AsResource());
        flag.Value = DriverValue.True;
        Assert.Equal(alternate, Result(image).Output.AsResource());
        Assert.Equal(fallback, image.Source);
        flag.Value = DriverValue.False;
        Assert.Equal(fallback, Result(image).Output.AsResource());
        Assert.True(surface.TryGetDriverResult(video, read.Id, out var rejected));
        Assert.NotNull(rejected.Issue);
        Assert.Equal(video.Source, rejected.Output.AsResource());
    }
}
