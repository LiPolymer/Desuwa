using System.IO.Compression;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Driving;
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
        var source = _registry.Create<ResourceCollectionDriver>();
        source.Source = new ResourceCollection.Snapshot([b, a, a]);
        shape.FillModel.Drivers.For("source").Operations = [source, sequence];
        var codec = new SceneSerializer(_registry);
        var doc = codec.Deserialize(codec.Serialize(TestRegistry.CreateDocument(_registry, root => root.Children.Add(shape))));
        var copy = Assert.IsType<ShapeElement>(Assert.Single(((IContainer)doc.Root).Children));
        var found = new List<FileReference>();
        _registry.VisitFiles(doc, file => { if (file.Value is { } item) found.Add(item); });
        Assert.Equal(2, found.Count(x => x == a));
        Assert.Contains(b, found);
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(copy.FillModel, sequence.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(a, result.Output.AsResource());
        Assert.NotEqual(a, copy.FillModel.Source);
    }

    SceneDocument Slideshow(ResourceCollection source) =>
        Assert.Single(_registry.CollectionScenes, entry => entry.Constraint == MediaFiles.Image).Create(source, "Slides");

    static ResourceCollection Source(Element element) {
        var instance = Assert.IsType<PrefabElement>(element);
        Assert.Equal(PluginPrefab.IdFor("desuwa.core:slideshow"), instance.PrefabId);
        return Assert.IsAssignableFrom<ResourceCollection>(Assert.Single(instance.Overrides).Value.Signal.AsResource());
    }

    [Fact]
    public void SlideshowOverridesReachMediaDirectlyAfterRegistryReload() {
        var id = PluginPrefab.IdFor("desuwa.core:slideshow");
        var catalog = Assert.Single(_registry.ElementCatalog, entry => entry.PrefabId == id);
        Assert.Equal("壁纸", catalog.Category);
        Assert.NotNull(catalog.IconFactory);
        var master = Assert.IsType<ElementPrefabDocument>(_registry.FindPrefab(id)!.Load(new PrefabSerializer(_registry)));
        var parameters = master.ResolveParameters(_registry).ToDictionary(p => p.Source.Field!.Id);
        Assert.Equal(MediaFiles.Image, parameters["source"].DefaultValue.Signal.Constraint!.CollectionMember);
        Assert.Equal(1.2, parameters["duration"].DefaultValue.Signal.AsNumber());
        var image = new FileReference.External("a.png");
        var scene = Slideshow(new ResourceCollection.Snapshot([new FileReference.External("skip.mp4"), image]));
        var instance = Assert.IsType<PrefabElement>(Assert.Single(((IContainer)scene.Root).Children));
        void Set(string field, object value) {
            var parameter = parameters[field];
            instance.SetOverride(parameter.Id, parameter.EncodeFromObject(value));
        }
        Set("interval", 8.5);
        Set("shuffle", true);
        Set("duration", .75);
        Set("stretch", Stretch.Uniform);
        Set("alignmentX", AlignmentX.Right);
        Set("alignmentY", AlignmentY.Bottom);

        var registry = TestRegistry.CreateCore();
        var copy = new SceneSerializer(registry).Deserialize(new SceneSerializer(_registry).Serialize(scene));
        using var scoped = new ScopedAssetServices(null, new AssetLibrary(_dir, registry), new PrefabLibrary(_dir, registry));
        using var session = SceneSession.CreateIsolated(copy, registry, ScenePurpose.Preview, scoped);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetPrefabTarget(instance.Id, out var child, out var nested, out _));
        Assert.Equal(ScenePurpose.Preview, child!.Purpose);
        var media = Assert.IsType<MediaElement>(Assert.Single(((IContainer)nested!.Document.Root).Children));
        var view = Assert.IsType<MediaView>(nested.FindHost(media.Id)!.View);
        Assert.False(view.HasFrame);
        Assert.Equal(TransitionKind.CrossFade, media.Transition.Kind);
        Assert.Equal(.75, media.Transition.Duration);
        Assert.Equal(Stretch.Uniform, media.Stretch);
        Assert.Equal(AlignmentX.Right, media.AlignmentX);
        Assert.Equal(AlignmentY.Bottom, media.AlignmentY);
        Assert.Empty(media.Drivers.Get("source"));
        Assert.Empty(nested.Document.Variables);
        Assert.Equal(8.5, media.Interval);
        Assert.True(media.Shuffle);
        var slides = Assert.IsType<ResourceCollection.Snapshot>(media.Source);
        Assert.Equal(image, slides.Items[1]);

        media.SetMetadata(0, 0, 0, "private media error");
        var issue = Assert.Single(Desuwa.Framework.Runtime.SceneDiagnostics.Collect(surface, instance.Id.ToString()));
        Assert.Equal(media.Id, issue.TargetId);
        Assert.Equal(instance.Id, Assert.Single(issue.InstancePath!));
        Assert.Empty(Desuwa.Framework.Runtime.SceneDiagnostics.Collect(surface, copy.Root.Id.ToString()));
    }

    [Fact]
    public void UnsetMediaDoesNotBlockCaptureButAnUnpresentedImageDoes() {
        var media = new MediaElement();
        var document = TestRegistry.CreateDocument(_registry, root => root.Children.Add(media));
        using var session = SceneSession.CreateIsolated(document, _registry, ScenePurpose.Preview);
        using var surface = session.CreateSurface();
        var readiness = Assert.IsAssignableFrom<Desuwa.Framework.Runtime.IFrameReadiness>(surface.FindHost(media.Id)!.View);
        Assert.True(readiness.HasFrame);
        media.Source = new FileReference.External("pending.png");
        Assert.False(readiness.HasFrame);
        media.Source = null;
        Assert.True(readiness.HasFrame);
    }

    [Fact]
    public async Task WallpaperImportsKeepFolderLinksAndOrderedImageOverrides() {
        var assets = new AssetLibrary(_dir, _registry);
        var import = new WallpaperMedia(_registry, assets);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "album")).FullName;
        var a = Path.Combine(folder, "a.png");
        var b = Path.Combine(folder, "b.png");
        using (var bitmap = new SkiaSharp.SKBitmap(1, 1)) {
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(a, png.ToArray());
        }
        File.Copy(a, b);
        var linked = await import.CreateAsync(import.Identify([folder]), false, default);
        var instance = Assert.Single(((IContainer)linked.Root).Children);
        Assert.Equal(new ResourceCollection.Folder(folder), Source(instance));
        var reference = Assert.Single(MediaReference.Collect(_registry, linked, assets));
        Assert.True(reference.Type.IsDirectory);
        Assert.Equal(folder, reference.Path);
        var managed = await assets.ImportAsync(a, default);
        _registry.VisitFiles(linked, slot => slot.Freeze(new ResourceCollection.Snapshot([managed])));
        Assert.Equal(managed, Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(Source(instance)).Items));

        var multiple = await import.CreateAsync(import.Identify([b, a, b]), false, default);
        var snapshot = Assert.IsType<ResourceCollection.Snapshot>(Source(Assert.Single(((IContainer)multiple.Root).Children)));
        Assert.Equal(new FileReference[] { new FileReference.External(b), new FileReference.External(a), new FileReference.External(b) },
            snapshot.Items);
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
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "nested", Slideshow(new ResourceCollection.Folder(folder)));
        services.Prefabs.Save(prefab);
        var media = new MediaElement();
        var seq = _registry.Create<ResourceSequenceDriver>();
        var sourceDriver = _registry.Create<ResourceCollectionDriver>();
        var id = await library.SaveCollectionAsync(null, "sky", [new ResourceCollection.Query(group)], default);
        sourceDriver.Source = new ResourceCollection.Named(id);
        media.Drivers.For("source").Operations = [sourceDriver, seq];
        var document = Slideshow(new ResourceCollection.Snapshot([managed, external, managed]));
        var root = (IContainer)document.Root;
        root.Children.Add(new PrefabElement { PrefabId = prefab.Id });
        root.Children.Add(media);
        root.Children.Add(new MediaElement { Source = new ResourceCollection.Named(id) });
        var scene = scenes.Add("test", document);
        var before = scenes.ReadSnapshot(scene.Id);
        var packages = new WallpaperPackageService(scenes, library, services.Prefabs);
        var package = Path.Combine(_dir, "test.zip");
        Assert.Equal(Path.GetFullPath(external.Path), Assert.Single((await packages.InspectExportAsync(scene.Id, default)).ExternalPaths));
        await packages.ExportAsync(scene.Id, package, new(), default);
        Assert.Equal(before, scenes.ReadSnapshot(scene.Id));
        using (var zip = ZipFile.OpenRead(package)) Assert.Equal(2, zip.Entries.Count(e => e.FullName.StartsWith("assets/")));
        Directory.Delete(folder, true);
        await library.DeleteCollectionAsync(id, default);
        await library.DeleteGroupAsync(group, default);
        var imported = await packages.ImportAsync(package, new(), default);
        var bundle = scenes.Bundles.GetBundle(imported.Id)!;
        var copy = new SceneSerializer(_registry).Deserialize(scenes.ReadSnapshot(imported.Id));
        var children = ((IContainer)copy.Root).Children;
        var snapshot = Assert.IsType<ResourceCollection.Snapshot>(Source(children[0]));
        Assert.Equal(3, snapshot.Items.Length);
        Assert.Equal(snapshot.Items[0], snapshot.Items[2]);
        Assert.NotEqual(snapshot.Items[0], snapshot.Items[1]);
        Assert.All(snapshot.Items, item => Assert.True(File.Exists(bundle.Assets.Resolve(item))));
        var direct = Assert.IsType<MediaElement>(children[3]);
        Assert.Equal(snapshot.Items[0], Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(direct.Source).Items));
        var driven = Assert.IsType<ResourceCollectionDriver>(children[2].Drivers.Get("source")[0]);
        Assert.Equal(snapshot.Items[0], Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(driven.Source).Items));
        var nested = Assert.IsType<ElementPrefabDocument>(bundle.Prefabs.Load(prefab.Id));
        var source = Source(Assert.Single(((IContainer)nested.Content.Root).Children));
        Assert.Equal(snapshot.Items[1], Assert.Single(Assert.IsType<ResourceCollection.Snapshot>(source).Items));
        Assert.False(bundle.Prefabs.Exists(PluginPrefab.IdFor("desuwa.core:slideshow")));
    }
}
