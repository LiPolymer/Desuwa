using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class BlockTraversalTests {
    [Fact]
    public void StoredReferencesIncludeDormantDriversAndKeepPortsSeparate() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var variable = new SceneVariable();
        doc.Variables.Add(variable);
        var output = new SceneVariable();
        output.Drivers.For("value").Operations = [new VariableDriver(variable.Id)];
        var child = registry.Create<ShapeElement>();
        child.Drivers.For("cornerRadius").Operations = [new VariableDriver(output.Id) { PortKind = output.Kind }];
        var layout = registry.Create<FreeArrangement>();
        var placement = new FreePlacement();
        placement.Drivers.For("left").Operations = [new VariableDriver(variable.Id) { IsEnabled = false }];
        var modifier = registry.Create<OpacityModifier>();
        modifier.Drivers.For("opacity").Operations = [new VariableDriver(variable.Id)];
        doc.Board = new() {
            Detached = [new(child, doc.Root.Id, 0, [new(layout.Id, registry[layout].Id, placement)]),
                new(modifier, child.Id, 0, [])],
            Nodes = [new(Guid.NewGuid(), "signal", [output])]
        };

        List<ContentNodeVisit> nodes = [];
        ContentGraph.Walk(doc, registry, nodes.Add);
        var saved = Assert.Single(nodes, n => n.Model == placement);
        Assert.Same(child, saved.OwningElement);
        Assert.Null(saved.Parent);
        Assert.Same(registry[layout].Placement, saved.Registration);
        var counts = doc.Variables.CountReferences(registry);
        Assert.Equal(3, counts[variable.Id]);
        Assert.DoesNotContain(output.Id, counts.Keys);
        List<ContentReferenceHit> hits = [];
        ContentGraph.VisitReferences(doc, registry, hits.Add);
        Assert.Equal(output.Id, Assert.Single(hits, h => h.Reference.Kind == ReferenceKind.Port).Reference.TargetId);
        Assert.Empty(ContentGraph.CollectVariableIds(child, registry));
        Assert.False(doc.Variables.HasUnknownReferences());
        placement.Drivers.For("left").Operations = [new MissingDriver("gone:operation", new())];
        Assert.True(doc.Variables.HasUnknownReferences());
    }

    [Fact]
    public void ValidationChecksOutputIdentityAndTypeEvenOnDetachedModifiers() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var modifier = registry.Create<OpacityModifier>();
        var output = new SceneVariable();
        var variable = new SceneVariable();
        doc.Variables.Add(variable);
        doc.Board = new() {
            Detached = [new(modifier, doc.Root.Id, 0, [])],
            Nodes = [new(Guid.NewGuid(), "signal", [output])]
        };
        var stack = modifier.Drivers.For("opacity");
        void Validate() => AuthoringValidation.Verify(doc, registry, null, _ => false);
        stack.Operations = [new VariableDriver(output.Id) { PortKind = output.Kind }];
        Validate();
        stack.Operations = [new VariableDriver(output.Id)];
        Assert.Throws<InvalidDataException>(Validate);
        stack.Operations = [new VariableDriver(variable.Id) { PortKind = output.Kind }];
        Assert.Throws<InvalidDataException>(Validate);
        stack.Operations = [new VariableDriver(output.Id) { PortKind = DriverValueKind.Bool }];
        Assert.Throws<InvalidDataException>(Validate);
    }

    [Fact]
    public void ManagedAssetsMatchAcrossDiskAndLiveIndexesWithAndWithoutBoard() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var codec = new SceneSerializer(registry);
        var asset = new AssetId(Guid.NewGuid());
        var file = new FileReference.Managed(asset, ".png");
        SceneVariable Image() => new() { Kind = DriverValueKind.Resource, Value = DriverValue.FromResource(MediaFiles.Image, file) };
        doc.Variables.Add(Image());
        Assert.Equal(asset, Assert.Single(SceneDependencies.Read(registry, codec.Serialize(doc)).Managed).Id);
        var media = registry.Create<MediaElement>();
        media.Source = file;
        doc.Board = new() {
            Detached = [new(media, doc.Root.Id, 0, [])],
            Nodes = [new(Guid.NewGuid(), "image", [Image()])]
        };
        var disk = SceneDependencies.Read(registry, codec.Serialize(doc));
        var live = SceneDependencies.Live(registry, doc);
        Assert.Equal(3, disk.Managed.Count);
        Assert.Equal(3, live.Managed.Count);
        Assert.All(disk.Managed, use => Assert.Equal(asset, use.Id));
        Assert.All(live.Managed, use => Assert.Equal(asset, use.Id));
        Assert.Equal(media.Id, Assert.Single(disk.Managed, use => use.Site.ElementId != doc.Root.Id).Site.ElementId);
        Assert.Equal(asset, Assert.Single(ContentGraph.CollectAssetIds(doc, registry)));
        Assert.Throws<InvalidDataException>(() => AuthoringValidation.Verify(doc, registry, null, _ => false));
    }

    [Fact]
    public async Task DetachedOnlySceneKeepsExternalFilesThroughPackageRoundTrip() {
        var dir = Directory.CreateTempSubdirectory();
        try {
            var registry = TestRegistry.CreateCore();
            var scenes = new SceneLibrary(dir.FullName, registry);
            var packages = new WallpaperPackageService(scenes, new AssetLibrary(dir.FullName, registry), new PrefabLibrary(dir.FullName, registry));
            var path = Path.Combine(dir.FullName, "staged.png");
            await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
            var doc = TestRegistry.CreateDocument(registry);
            var media = registry.Create<MediaElement>();
            media.Source = new FileReference.External(path);
            doc.Board = new() { Detached = [new(media, doc.Root.Id, 0, [])] };
            var scene = scenes.Add("Staged", doc);
            var summary = await SceneSummary.TryReadFileAsync(scenes.GetScenePath(scene.Id), default);
            Assert.Equal(2, summary!.ElementCount);
            var package = Path.Combine(dir.FullName, "staged.zip");
            await packages.ExportAsync(scene.Id, package, new(), default);
            var imported = await packages.ImportAsync(package, new(), default);
            var copy = new SceneSerializer(registry).Deserialize(scenes.ReadSnapshot(imported.Id));
            Assert.Empty(((IContainer)copy.Root).Children);
            var saved = Assert.IsType<MediaElement>(Assert.Single(copy.Board.Detached).Model);
            Assert.IsType<FileReference.Managed>(saved.Source);
        } finally {
            dir.Delete(true);
        }
    }
}
