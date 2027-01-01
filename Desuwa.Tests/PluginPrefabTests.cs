using System.IO.Compression;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Sources;
using Desuwa.Editor;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class PluginPrefabTests : IDisposable {
    readonly string _dir = Directory.CreateTempSubdirectory("desuwa-prefab-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    sealed class Widgets(bool duplicate = false) : IPlugin {
        public string Id => "test.widgets";
        public void Register(PluginBuilder builder) {
            var inner = builder.ElementPrefab("inner", "Inner", r => TestRegistry.CreateDocument(r)).Id;
            builder.ElementPrefab(duplicate ? "inner" : "outer", "Outer", r => TestRegistry.CreateDocument(r,
                root => root.Children.Add(new PrefabElement { PrefabId = inner })), "Nested widget")
                .Catalog("Widgets");
        }
    }

    [Fact]
    public void CatalogListsPublicWidgetsWithoutExposingInternalDependencies() {
        var loader = new PluginLoader();
        loader.Load(new Widgets());
        var registry = loader.Registry;
        var entry = Assert.Single(registry.ElementCatalog);
        Assert.Equal("Widgets", entry.Category);
        Assert.Equal("Nested widget", entry.Description);
        using var services = new ScopedAssetServices(null, new AssetLibrary(_dir, registry), new PrefabLibrary(_dir, registry));
        Assert.Equal(PluginPrefab.IdFor("test.widgets:outer"), Assert.Single(services.ListPrefabs()).Id);
        Assert.True(services.Describe(PluginPrefab.IdFor("test.widgets:inner"))!.IsReadOnly);
    }

    [Fact]
    public void FailedRegistrationIsAtomicAndPluginKeysSurviveReload() {
        var loader = new PluginLoader();
        Assert.Throws<InvalidOperationException>(() => loader.Load(new Widgets(true)));
        Assert.Empty(loader.Registry.Prefabs);
        loader.Load(new Widgets());
        var other = new PluginLoader();
        other.Load(new Widgets());
        foreach (var item in loader.Registry.Prefabs)
            Assert.Equal(item.Info, other.Registry.FindPrefab(item.Info.Id)?.Info);
    }

    [Fact]
    public void ReadOnlyMasterAllowsIndependentInstancesCopyAndUnpackWithDrivers() {
        var registry = TestRegistry.CreateCore();
        var library = new PrefabLibrary(_dir, registry);
        var bundle = new SceneBundle("scene", Path.Combine(_dir, "bundle"), registry);
        using var scoped = new ScopedAssetServices(bundle, new AssetLibrary(_dir, registry), library);
        var id = PluginPrefab.IdFor("desuwa.core:floating-clock");
        Assert.True(scoped.Describe(id)!.IsReadOnly);
        Assert.Null(scoped.OwnerLibraryOf(id));
        var master = Assert.IsType<ElementPrefabDocument>(scoped.Resolve(id));
        var parameter = Assert.Single(master.ResolveParameters(registry));
        Assert.True(parameter.Drivable);
        Assert.Throws<InvalidDataException>(() => library.Save(master));
        Assert.Throws<InvalidDataException>(() => bundle.Prefabs.Save(master));
        Assert.False(library.Delete(id));
        master.Content.Root.Name = "edited";
        Assert.NotEqual("edited", Assert.IsType<ElementPrefabDocument>(scoped.Resolve(id)).Content.Root.Name);
        var instance = new PrefabElement { PrefabId = id };
        instance.SetOverride(parameter.Id, DriverValue.FromString("HH:mm:ss"));
        var op = registry.Create<StringDriver>();
        op.Value = "mm:ss";
        var slot = PrefabParameters.SlotIdFor(parameter.Id);
        instance.Drivers.For(slot).Operations = [op];
        var scene = TestRegistry.CreateDocument(registry, root => root.Children.Add(instance));
        using var session = SceneSession.CreateIsolated(scene, registry, ScenePurpose.Editor, scoped);
        using var workspace = new EditorWorkspace(registry, session.History);
        var actions = new PrefabActions(session, workspace, null, null, (_, _) => Assert.Fail("Opened read-only master"));
        actions.EditPrefab(instance);
        actions.EditPrefabById(id);
        Assert.True(actions.CanCopyAndSwitch([instance]));
        Assert.True(actions.CanUnpack([instance]));
        var copyId = scoped.SavePluginCopy(id, "Mine");
        Assert.NotEqual(id, copyId);
        Assert.Equal(id, instance.PrefabId);
        Assert.False(scoped.Describe(copyId)!.IsReadOnly);
        Assert.Equal(parameter.Id, Assert.Single(scoped.Resolve(copyId)!.ResolveParameters(registry)).Id);
        workspace.EditStructure(() => instance.PrefabId = copyId, [instance]);
        Assert.True(actions.CanEditPrefab([instance]));
        session.History.Replay(false);
        Assert.Equal(id, instance.PrefabId);
        var (root, _) = library.Serializer.UnpackInto(master, instance.Overrides, scene, instance.Drivers);
        var clock = Assert.IsType<ClockElement>(Assert.Single(Assert.IsType<ContainerElement>(root).Children));
        Assert.Equal("HH:mm:ss", clock.Format);
        Assert.Equal("mm:ss", Assert.IsType<StringDriver>(Assert.Single(clock.Drivers.Get("format"))).Value);
    }

    [Fact]
    public void MusicCardUnpacksAndReopensWithOneSharedSmoothedSignal() {
        var registry = TestRegistry.CreateCore();
        var library = new PrefabLibrary(_dir, registry);
        using var services = new ScopedAssetServices(null, new AssetLibrary(_dir, registry), library);
        var id = PluginPrefab.IdFor("desuwa.core:music-card");
        var definition = Assert.IsType<ElementPrefabDocument>(services.Resolve(id));
        var original = definition.Content.Board.Outputs.Select(p => p.Id).ToHashSet();
        var doc = TestRegistry.CreateDocument(registry);
        var (card, variables) = library.Serializer.UnpackInto(definition, new PrefabElement().Overrides, doc);
        Assert.Empty(variables);
        ((Desuwa.Framework.Elements.IContainer)doc.Root).Children.Add(card);
        var saved = new SceneLibrary(_dir, registry);
        using var overrides = saved.Overrides;
        var item = saved.Add("音乐", doc);
        var reopened = saved.OpenScene(item.Id).Load(out _)!;
        var content = library.Serializer.ExtractContainerDocument(reopened,
            (Desuwa.Framework.Elements.IContainer)((Desuwa.Framework.Elements.IContainer)reopened.Root).Children.Single());
        Assert.Empty(content.Variables);
        var player = Assert.Single(content.Board.Nodes, n => n.Outputs.Length == 4);
        Assert.Equal([DriverValueKind.Resource, DriverValueKind.String, DriverValueKind.String, DriverValueKind.Number],
            player.Outputs.Select(o => o.Kind));
        var shared = Assert.Single(content.Board.Nodes, n => n.Outputs.Length == 1).Outputs.Single();
        Assert.Equal(["desuwa.core:audio", "desuwa.core:smooth"], shared.Drivers.Get("value").Select(d => d.SourceId));
        var refs = new List<Guid>();
        ContentGraph.VisitReferences(content, registry, hit => {
            if (hit.Reference.Kind == ReferenceKind.Port) refs.Add(hit.Reference.TargetId!.Value);
        });
        Assert.Equal(2, refs.Count(v => v == shared.Id));
        Assert.All(player.Outputs, output => Assert.Contains(output.Id, refs));
        Assert.DoesNotContain(refs, original.Contains);
        Assert.Equal(2, refs.Count(v => v == player.Outputs[3].Id));
    }

    [Fact]
    public async Task PackageEmbedsUserMasterButOnlyLinksNestedPluginDefinitions() {
        var loader = new PluginLoader();
        App.LoadBuiltIns(loader);
        loader.Load(new Widgets());
        var registry = loader.Registry;
        var scenes = new SceneLibrary(_dir, registry);
        var prefabs = new PrefabLibrary(_dir, registry);
        var assets = new AssetLibrary(_dir, registry);
        var packages = new WallpaperPackageService(scenes, assets, prefabs);
        var linked = PluginPrefab.IdFor("test.widgets:outer");
        var local = new ElementPrefabDocument(Guid.NewGuid(), "Local", TestRegistry.CreateDocument(registry,
            root => root.Children.Add(new PrefabElement { PrefabId = linked })));
        prefabs.Save(local);
        var preset = scenes.Add("Test", TestRegistry.CreateDocument(registry,
            root => root.Children.Add(new PrefabElement { PrefabId = local.Id })));
        var path = Path.Combine(_dir, "wallpaper.zip");
        Assert.Empty((await packages.InspectExportAsync(preset.Id, default)).MissingIssues);
        await packages.ExportAsync(preset.Id, path, new(), default);
        using (var zip = ZipFile.OpenRead(path))
            Assert.Equal(WallpaperPackage.PrefabEntryPath(local.Id), Assert.Single(zip.Entries, e => e.FullName.StartsWith("prefabs/")).FullName);
        using var present = await packages.InspectAsync(path, default);
        Assert.Empty(present.MissingPlugins);
        var receiver = TestRegistry.CreateCore();
        var target = Path.Combine(_dir, "receiver");
        var imported = new SceneLibrary(target, receiver);
        var other = new WallpaperPackageService(imported, new AssetLibrary(target, receiver), new PrefabLibrary(target, receiver));
        using var absent = await other.InspectAsync(path, default);
        Assert.Contains(absent.MissingPlugins, p => p.EndsWith("test.widgets:outer"));
        Assert.Contains(absent.MissingPlugins, p => p.EndsWith("test.widgets:inner"));
        var result = await other.ImportAsync(path, new(), default);
        var bundle = imported.Bundles.GetBundle(result.Id)!;
        var saved = Assert.IsType<ElementPrefabDocument>(bundle.Prefabs.Load(local.Id));
        Assert.Contains(linked, ContentGraph.CollectPrefabIds(saved.Content.Root, receiver));
        Assert.False(bundle.Prefabs.Exists(linked));
        using var preview = new ScopedAssetServices(null, assets, prefabs);
        Assert.NotNull(preview.Resolve(linked));
        using var missing = new ScopedAssetServices(bundle, new AssetLibrary(target, receiver), new PrefabLibrary(target, receiver));
        Assert.Null(missing.Resolve(linked));
    }
}
