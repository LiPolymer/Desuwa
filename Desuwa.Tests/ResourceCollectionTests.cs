using System.IO.Compression;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Elements.Slideshow;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class ResourceCollectionTests : IDisposable {
    readonly string _dir = Directory.CreateTempSubdirectory("desuwa-collection-").FullName;
    readonly PluginRegistry _registry = TestRegistry.CreateCore();
    public void Dispose() => Directory.Delete(_dir, true);

    string Put(string name) {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, name);
        return path;
    }

    [Fact]
    public async Task GroupIdentityAndTagFilterSurviveRenameButNeverBroadenOnDeletion() {
        var assets = new AssetLibrary(_dir, _registry);
        var services = new AssetServices(assets, _registry);
        var group = await assets.EnsureGroupAsync(null, "outer", default);
        var child = await assets.EnsureGroupAsync(group, "sub", default);
        var first = await assets.ImportAsync(Put("sunrise.png"), default, groupId: child);
        var second = await assets.ImportAsync(Put("Sun.mp4"), default, groupId: group);
        await assets.EditAsync([first.AssetId, second.AssetId], new(Tags: ["Sky"]), default);
        await assets.ImportAsync(Put("sunset.png"), default, groupId: group);
        var query = new ResourceCollection.Query(group, true, "sky", "sun");
        await assets.RenameGroupAsync(group, "renamed", default);
        Assert.Equal(new FileReference[] { second, first }, await query.ResolveAsync(MediaFiles.Visual, services, default));
        Assert.Equal(first, Assert.Single(await query.ResolveAsync(MediaFiles.Image, services, default)));
        Assert.Equal(second, Assert.Single(assets.Query(query with { Recursive = false })));
        Assert.Equal(first, await assets.ImportAsync(Path.Combine(_dir, "sunrise.png"), default, groupId: group));
        Assert.Equal(child, assets.Find(first.AssetId)!.GroupId);
        await assets.DeleteGroupAsync(group, default);
        Assert.Empty(assets.Query(query));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await query.ResolveAsync(MediaFiles.Image, services, new(true)));
    }

    [Fact]
    public async Task LegacyFolderIndexRowsStayOpaqueWhenAddingAnIndependentFile() {
        var store = Directory.CreateDirectory(Path.Combine(_dir, "assets"));
        var index = Path.Combine(store.FullName, "library.json");
        var oldId = Guid.NewGuid();
        var row = new { Id = oldId, Name = "old", RelativePath = "albums/" + new string('a', 64) };
        await File.WriteAllTextAsync(index, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Groups = Array.Empty<object>(), Assets = new[] { row } }));
        var assets = new AssetLibrary(_dir, _registry);
        var reference = await assets.ImportAsync(Put("new.png"), default);
        Assert.Equal(reference, Assert.Single(new AssetLibrary(_dir, _registry).Entries).Reference);
        Assert.Contains(oldId.ToString(), await File.ReadAllTextAsync(index));
    }

    [Fact]
    public void SequenceFiltersVideosForBrushAndPreservesRepeatedOccurrences() {
        var a = new FileReference.External("a.png");
        var b = new FileReference.External("b.mp4");
        var shape = new ShapeElement { Fill = new ImageSpec(new FileReference.External("base.png")) };
        var sequence = _registry.Create<ResourceSequenceDriver>();
        sequence.Source = new ResourceCollection.Snapshot([b, a, a]);
        shape.FillModel.Drivers.For("source").Operations = [sequence];
        var codec = new SceneSerializer(_registry);
        var doc = codec.Deserialize(codec.Serialize(TestRegistry.CreateDocument(_registry, root => root.Children.Add(shape))));
        var copy = Assert.IsType<ShapeElement>(Assert.Single(((IContainer)doc.Root).Children));
        var found = new List<FileReference>();
        _registry.VisitFiles(doc, file => { if (file.Value is { } item) found.Add(item); });
        Assert.Equal(2, found.Count(x => x == a));
        Assert.Contains(b, found);
        using var session = new SceneSession(doc, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(copy.FillModel, sequence.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(a, result.Output.AsResource());
        Assert.NotEqual(a, copy.FillModel.Source);
    }

    [Fact]
    public async Task PublishFreezesFolderGroupAndPrefabAndKeepsDuplicateOrder() {
        var services = new AssetServices(new AssetLibrary(_dir, _registry), _registry);
        var library = services.Library;
        var group = await library.CreateGroupAsync(null, "sky", default);
        var managed = await library.ImportAsync(Put("sun.png"), default, groupId: group);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "external")).FullName;
        var external = new FileReference.External(Put("external/moon.png"));
        Put("external/clip.mp4");
        var scenes = new SceneLibrary(_dir, _registry);
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "nested", TestRegistry.CreateDocument(_registry,
            root => root.Children.Add(new SlideshowElement { Source = new ResourceCollection.Folder(folder) })));
        services.Prefabs.Save(prefab);
        var media = new MediaElement();
        var seq = _registry.Create<ResourceSequenceDriver>();
        seq.Source = new ResourceCollection.Query(group);
        media.Drivers.For("source").Operations = [seq];
        var scene = scenes.Add("test", TestRegistry.CreateDocument(_registry, root => {
            root.Children.Add(new SlideshowElement { Source = new ResourceCollection.Snapshot([managed, external, managed]) });
            root.Children.Add(new PrefabElement { PrefabId = prefab.Id });
            root.Children.Add(media);
        }));
        var before = scenes.ReadSnapshot(scene.Id);
        var packages = new WallpaperPackageService(scenes, library, services.Prefabs);
        var package = Path.Combine(_dir, "test.zip");
        Assert.Equal(Path.GetFullPath(external.Path), Assert.Single((await packages.InspectExportAsync(scene.Id, default)).ExternalPaths));
        await packages.ExportAsync(scene.Id, package, new(), default);
        Assert.Equal(before, scenes.ReadSnapshot(scene.Id));
        using (var zip = ZipFile.OpenRead(package)) Assert.Equal(2, zip.Entries.Count(e => e.FullName.StartsWith("assets/")));
        Directory.Delete(folder, true);
        await library.DeleteGroupAsync(group, default);
        var imported = await packages.ImportAsync(package, new(), default);
        var bundle = scenes.Bundles.GetBundle(imported.Id)!;
        var copy = new SceneSerializer(_registry).Deserialize(scenes.ReadSnapshot(imported.Id));
        var children = ((IContainer)copy.Root).Children;
        var snapshot = Assert.IsType<ResourceCollection.Snapshot>(((SlideshowElement)children[0]).Source);
        Assert.Equal(3, snapshot.Items.Length);
        Assert.Equal(snapshot.Items[0], snapshot.Items[2]);
        Assert.NotEqual(snapshot.Items[0], snapshot.Items[1]);
        Assert.All(snapshot.Items, item => Assert.True(File.Exists(bundle.Assets.Resolve(item))));
        var driven = Assert.IsType<ResourceSequenceDriver>(Assert.Single(children[2].Drivers.Get("source")));
        Assert.Equal(snapshot.Items[0], Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(driven.Source).Items));
        var nested = Assert.IsType<ElementPrefabDocument>(bundle.Prefabs.Load(prefab.Id));
        var slide = Assert.IsType<SlideshowElement>(Assert.Single(((IContainer)nested.Content.Root).Children));
        Assert.Equal(snapshot.Items[1], Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(slide.Source).Items));
    }
}
