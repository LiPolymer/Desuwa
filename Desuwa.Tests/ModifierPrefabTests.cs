using System.IO.Compression;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class ModifierPrefabTests : IDisposable {
    readonly string _dir = Directory.CreateTempSubdirectory("desuwa-stack-").FullName;
    readonly Desuwa.Framework.Plugins.PluginRegistry _registry = TestRegistry.CreateCore();
    readonly ScopedAssetServices _scoped;
    public ModifierPrefabTests() => _scoped = new(null, new AssetLibrary(_dir, _registry), new PrefabLibrary(_dir, _registry));
    public void Dispose() {
        _scoped.Dispose();
        Directory.Delete(_dir, true);
    }

    PrefabModifier Save(params Modifier[] members) {
        var doc = ModifierPrefabs.Extract("Test", members, [], _registry);
        _scoped.GlobalPrefabs.Save(doc);
        return new PrefabModifier { PrefabId = doc.Id };
    }

    [Fact]
    public void HostCapabilitiesAndSingletonsApplyAcrossGroupBoundaries() {
        var text = new ClockElement();
        var panel = new ContainerElement();
        var group = Save(new OpacityModifier(), new TypographyModifier(), new HoverOpacityModifier());
        Assert.NotNull(ModifierPrefabs.Issue(panel, group, _registry, _scoped, true));
        Assert.Null(ModifierPrefabs.Issue(text, group, _registry, _scoped, true));
        text.Modifiers.Add(group);
        Assert.NotNull(ModifierPrefabs.Issue(text, group, _registry, _scoped, true));
        var hover = new HoverOpacityModifier { IsEnabled = false };
        text.Modifiers.Add(hover);
        Assert.NotNull(ModifierPrefabs.Issue(text, hover, _registry, _scoped));
        group.IsEnabled = false;
        Assert.Null(ModifierPrefabs.Issue(text, hover, _registry, _scoped));
        Assert.NotNull(ModifierPrefabs.Issue(text, hover, _registry, _scoped, true));
        hover.IsEnabled = true;
        Assert.NotNull(ModifierPrefabs.Issue(text, group, _registry, _scoped));
        group.IsEnabled = true;
        Assert.Null(ModifierPrefabs.Issue(text, group, _registry, _scoped));
        Assert.NotNull(ModifierPrefabs.Issue(text, hover, _registry, _scoped));
        text.Modifiers.Move(1, 0);
        Assert.NotNull(ModifierPrefabs.Issue(text, group, _registry, _scoped));
    }

    [Fact]
    public void ExtractionRejectsNonPortableOrDiscontinuousStacks() {
        var host = new ContainerElement();
        var a = new OpacityModifier();
        var b = new ShadowModifier();
        host.Modifiers.Add(a);
        host.Modifiers.Add(new PaddingModifier());
        host.Modifiers.Add(b);
        Assert.Throws<InvalidOperationException>(() => Save(a, b));
        Assert.Throws<InvalidOperationException>(() => Save(new PrefabModifier()));
        Assert.Throws<InvalidOperationException>(() => Save(new HoverOpacityModifier(), new HoverOpacityModifier()));
        a.Drivers.For("opacity").Operations = [new VariableDriver(Guid.NewGuid())];
        Assert.Throws<InvalidOperationException>(() => Save(a));
        Assert.Equal(3, host.Modifiers.Count);
        Assert.Empty(_scoped.GlobalPrefabs.List());
    }

    [Fact]
    public void UnpackBakesOverridesAndPrependsInstanceDriversWithoutMutatingMaster() {
        var member = new OpacityModifier { Opacity = .4 };
        var op = _registry.Create<NumberDriver>();
        op.Value = .6;
        member.Drivers.For("opacity").Operations = [op];
        var id = Guid.NewGuid();
        var target = ModifierPrefabs.Candidates([member], _registry).Single(p => p.Model == member && p.Field?.Id == "opacity");
        var doc = ModifierPrefabs.Extract("Fade", [member, new ShadowModifier { IsEnabled = false }], [new(id, "Alpha", "", target.Target)], _registry);
        _scoped.GlobalPrefabs.Save(doc);
        var link = new PrefabModifier { PrefabId = doc.Id };
        link.SetOverride(id, DriverValue.FromNumber(.7));
        var variable = Guid.NewGuid();
        link.Drivers.For(PrefabParameters.SlotIdFor(id)).Operations = [new VariableDriver(variable)];
        var scene = TestRegistry.CreateDocument(_registry);
        scene.Root.Modifiers.Add(link);
        var codec = new SceneSerializer(_registry);
        var loaded = Assert.IsType<PrefabModifier>(Assert.Single(codec.Deserialize(codec.Serialize(scene)).Root.Modifiers));
        var unpacked = ModifierPrefabs.Unpack(loaded, _registry, _scoped);
        var opacity = Assert.IsType<OpacityModifier>(unpacked[0]);
        Assert.Equal(.7, opacity.Opacity);
        Assert.NotEqual(member.Id, opacity.Id);
        Assert.False(unpacked[1].IsEnabled);
        Assert.Collection(opacity.Drivers.Get("opacity"), d => Assert.Equal(variable, d.VariableId),
            d => Assert.Equal(.6, Assert.IsType<NumberDriver>(d).Value));
        var master = Assert.IsType<ModifierPrefabDocument>(_scoped.Resolve(doc.Id));
        Assert.Equal(.4, Assert.IsType<OpacityModifier>(master.Modifiers[0]).Opacity);
        ModifierPrefabs.ApplyDefaults(master, loaded, _registry);
        Assert.Equal(.7, Assert.IsType<OpacityModifier>(master.Modifiers[0]).Opacity);
        Assert.Single(master.Modifiers[0].Drivers.Get("opacity"));
        loaded.IsEnabled = false;
        Assert.All(ModifierPrefabs.Unpack(loaded, _registry, _scoped), m => Assert.False(m.IsEnabled));
        loaded.SetOverride(Guid.NewGuid(), DriverValue.True);
        Assert.Throws<InvalidOperationException>(() => ModifierPrefabs.Unpack(loaded, _registry, _scoped));
        _scoped.GlobalPrefabs.Delete(doc.Id);
        Assert.NotNull(ModifierPrefabs.Issue(scene.Root, link, _registry, _scoped));
        Assert.Throws<InvalidOperationException>(() => ModifierPrefabs.Unpack(loaded, _registry, _scoped));
    }

    [Fact]
    public async Task PackageKeepsPluginLinksAndRoundTripsPrivateStacksWithoutSyntheticScenes() {
        var plugin = PluginPrefab.IdFor("desuwa.core:soft-lift");
        var copyId = _scoped.SavePluginCopy(plugin, "My lift");
        var copy = Assert.IsType<ModifierPrefabDocument>(_scoped.Resolve(copyId));
        Assert.Equal(2, copy.ResolveParameters(_registry).Count);
        Assert.True(_scoped.Describe(plugin)!.IsReadOnly);
        var doc = TestRegistry.CreateDocument(_registry);
        doc.Root.Modifiers.Add(new PrefabModifier { PrefabId = plugin });
        doc.Root.Modifiers.Add(new PrefabModifier { PrefabId = copyId });
        var scenes = new SceneLibrary(_dir, _registry);
        var preset = scenes.Add("Lift", doc);
        var service = new WallpaperPackageService(scenes, _scoped.GlobalAssets, _scoped.GlobalPrefabs);
        var path = Path.Combine(_dir, "wallpaper.zip");
        await service.ExportAsync(preset.Id, path, new(), default);
        using (var zip = ZipFile.OpenRead(path)) {
            Assert.Null(zip.GetEntry(WallpaperPackage.PrefabEntryPath(plugin)));
            using var stream = zip.GetEntry(WallpaperPackage.PrefabEntryPath(copyId))!.Open();
            var content = JsonNode.Parse(stream)!["content"]!;
            Assert.Null(content["root"]);
            Assert.Equal(2, content["modifiers"]!.AsArray().Count);
        }
        using var inspection = await service.InspectAsync(path, default);
        Assert.Contains(inspection.Manifest.Plugins, key => key.EndsWith("desuwa.core:soft-lift"));
        Assert.Contains(_registry[copy.Modifiers[0]].Id, inspection.Manifest.Plugins);
        Assert.Empty(inspection.MissingPlugins);
        _scoped.GlobalPrefabs.Delete(copyId);
        var imported = await service.ImportAsync(path, new(), default);
        var bundle = scenes.Bundles.GetBundle(imported.Id)!;
        Assert.IsType<ModifierPrefabDocument>(bundle.Prefabs.Load(copyId));
        await ScopedAssetServices.PromotePrefabClosureToGlobalAsync(copyId, bundle, _scoped.GlobalAssets, _scoped.GlobalPrefabs, default);
        Assert.IsType<ModifierPrefabDocument>(_scoped.Resolve(copyId));
    }
}
