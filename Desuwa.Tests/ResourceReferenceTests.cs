using System.Text.Json;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Elements.Video;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Runtime;
using Desuwa.CorePlugin.Sources;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Plugins;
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
        var first = ResourceReference.Publish(bytes, "cover", new(Traits: ["image", "icon"]));
        bytes[0] = 9;
        var second = ResourceReference.Publish(bytes, "cover", new(Traits: ["image", "icon"]));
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
        Assert.True(MediaFiles.Image.MayAccept(first));
        Assert.False(MediaFiles.Video.MayAccept(first));
        Assert.Throws<JsonException>(() => DriverCodec.EncodeOverride(DriverValue.FromResource(MediaFiles.Image, first)));
    }

    sealed class Rules(ResourceConstraint rule) : IPlugin {
        public string Id => "rules";
        public void Register(PluginBuilder builder) => builder.ResourceConstraint(rule);
    }

    [Fact]
    public void ComposedRulesAreRegisteredWithoutFileAssetsAndRestoreByKey() {
        var icon = new ResourceConstraint("rules:icon", "图标", m => m.Traits?.Contains("icon") == true
            ? ConstraintResult.Accepted : ConstraintResult.Rejected);
        var small = MediaFiles.Image.And(icon).And(ResourceConstraint.MaxDimensions(512, 512));
        var graphic = ResourceReference.Publish([1], "vector", new(Width: 512, Height: 512, Traits: ["image", "icon", "svg"]));
        Assert.Equal(ConstraintResult.Accepted, small.Evaluate(graphic.Metadata));
        Assert.Equal(ConstraintResult.Rejected, small.Evaluate(graphic.Metadata with { Height = 513 }));
        Assert.Equal(ConstraintResult.Unknown, small.Not().Evaluate(graphic.Metadata with { Height = null }));
        Assert.Equal(ResourceCompatibility.Guaranteed, MediaFiles.Image.AcceptsOutput(small));
        Assert.Equal(ResourceCompatibility.Incompatible, MediaFiles.Video.AcceptsOutput(small));
        Assert.Equal(ResourceCompatibility.Conditional, small.AcceptsOutput(MediaFiles.Image));
        Assert.Equal(ResourceCompatibility.Incompatible, ResourceConstraint.Extensions(".png").AcceptsOutput(ResourceConstraint.Extensions("jpg")));
        var media = MediaFiles.Image.Or(MediaFiles.Video);
        var loader = new PluginLoader();
        loader.Load(new Desuwa.CorePlugin.CorePlugin(TimeProvider.System));
        loader.Load(new Rules(media));
        var registry = loader.Registry;
        var doc = TestRegistry.CreateDocument(registry);
        doc.Variables.Add(new SceneVariable { Kind = DriverValueKind.Resource, IsExposed = true,
            Value = DriverValue.FromResource(media, new FileReference.External("a.PNG")) });
        var serializer = new SceneSerializer(registry);
        var copy = serializer.Deserialize(serializer.Serialize(doc));
        Assert.Same(media, Assert.Single(copy.Variables).Value.Constraint);
        var exposed = Assert.Single(ParameterCatalog.Resolve(copy, registry));
        Assert.True(exposed.Accepts(DriverValue.FromResource(media, new FileReference.External("a.mp4"))));
        Assert.False(exposed.Accepts(DriverValue.FromResource(media, new FileReference.External("a.txt"))));
    }

    [Fact]
    public async Task DeferredFactsRespectLimitsCancellationAndFileSelection() {
        var path = Path.GetTempFileName();
        try {
            await File.WriteAllBytesAsync(path, [1, 2, 3]);
            var file = new FileReference.External(path);
            var rule = ResourceConstraint.Extensions("TMP").And(ResourceConstraint.MaxSize(3));
            Assert.True(rule.Files.Accepts(path));
            Assert.False(rule.Files.Accepts("a.jpg"));
            Assert.Equal(ConstraintResult.Unknown, rule.Evaluate(ResourceMetadata.Describe(file)));
            Assert.Equal(ConstraintResult.Accepted, await rule.CheckAsync(file, null));
            await rule.Files.ValidateAsync(path, default);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rule.CheckAsync(file, null, new(true)));
            await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
            await Assert.ThrowsAsync<InvalidDataException>(() => rule.Files.ValidateAsync(path, default));
            var probe = new ResourceConstraint("rules:probe", "带音轨", m => m.Has("audio"),
                (source, facts, token) => {
                    using var reader = source.OpenRead();
                    return ValueTask.FromResult(facts with { Capabilities = reader.ReadByte() == 1 ? ["audio"] : [] });
                });
            Assert.Equal(ConstraintResult.Accepted, await probe.CheckAsync(file, null));
            Assert.Equal(ConstraintResult.Rejected, await probe.CheckAsync(ResourceReference.Publish([2], "clip"), null));
        } finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void ConditionalConnectionChecksActualReferenceAndRetainsConsumerContract() {
        var registry = TestRegistry.CreateCore();
        var media = MediaFiles.Image.Or(MediaFiles.Video);
        var variable = new SceneVariable { Kind = DriverValueKind.Resource,
            Value = DriverValue.FromResource(media, new FileReference.External("first.png")) };
        var image = new ImageElement { Source = new FileReference.External("base.png") };
        var read = new VariableDriver(variable.Id);
        image.Drivers.For("source").Operations = [read];
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(image));
        doc.Variables.Add(variable);
        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(image, read.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Same(MediaFiles.Image, result.Output.Constraint);
        Assert.Equal(variable.Value.AsResource(), result.Output.AsResource());
        variable.Value = DriverValue.FromResource(media, new FileReference.External("second.mp4"));
        Assert.True(surface.TryGetDriverResult(image, read.Id, out result));
        Assert.NotNull(result.Issue);
        Assert.Equal(image.Source, result.Output.AsResource());
    }
    [Fact]
    public void ResourceVariablesAndOverridesParticipateInRoundTripCloneAndRelink() {
        var registry = TestRegistry.CreateCore();
        var original = new FileReference.Managed(new AssetId(Guid.NewGuid()), ".png");
        var variable = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Image, original), IsExposed = true };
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
        Assert.True(parameter.Accepts(DriverValue.FromResource(MediaFiles.Image, null)));
        Assert.False(parameter.Accepts(DriverValue.FromResource(MediaFiles.Video, null)));
        Assert.False(parameter.Accepts(DriverValue.FromResource(MediaFiles.Image, new FileReference.External("bad.mp4"))));
    }

    [Fact]
    public void BrushSourceIsAnImageSignalAndRetainsItsBaseWhenDrivenOrInactive() {
        var registry = TestRegistry.CreateCore();
        var basis = new FileReference.External("fallback.gif");
        var shape = new ShapeElement { Fill = new ImageSpec(basis) };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(shape));
        Assert.Equal(PresentationActivity.Animated, SceneActivity.Get(doc, registry));
        var image = new SceneVariable { Kind = DriverValueKind.Resource,
            Value = DriverValue.FromResource(MediaFiles.Image, new FileReference.External("cover.png")) };
        doc.Variables.Add(image);
        var read = new VariableDriver(image.Id);
        shape.FillModel.Drivers.For("source").Operations = [read];
        var codec = new SceneSerializer(registry);
        var restored = codec.Deserialize(codec.Serialize(doc));
        var copy = Assert.IsType<ShapeElement>(Assert.Single(Assert.IsAssignableFrom<Desuwa.Framework.Elements.IContainer>(restored.Root).Children));
        var field = TestRegistry.FindField<ResourceReference?>(registry, typeof(BrushModel), "source");
        Assert.True(field.AcceptsSignal(image.Value));
        Assert.False(field.AcceptsSignal(DriverValue.FromResource(MediaFiles.Video, new FileReference.External("x.mp4"))));
        using var session = new SceneSession(restored, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(copy.FillModel, read.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(image.Value.AsResource(), result.Output.AsResource());
        Assert.Equal(basis, Assert.IsType<ImageSpec>(copy.Fill).Source);
        copy.FillModel.Kind = BrushKind.Solid;
        Assert.Equal(PresentationActivity.Static, SceneActivity.Get(restored, registry));
        copy.FillModel.Kind = BrushKind.Image;
        Assert.Equal(basis, copy.FillModel.Source);
        Assert.Single(copy.FillModel.Drivers.Get("source"));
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
        var wrong = new SceneVariable { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Image, alternate) };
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
