using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class AuditHostServicesTests : IDisposable {
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"desuwa-host-audit-{Guid.NewGuid():N}");

    public AuditHostServicesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() {
        try {
            Directory.Delete(_dir, recursive: true);
        } catch {
            // Best-effort cleanup of temp test directory.
        }
    }

    string PutFile(string relativePath, byte[]? content = null) {
        var path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        return path;
    }

    [Fact]
    public void VariableOverrideStore_CachesReadsAndDebouncesWritesUntilFlush() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        var varId = Guid.NewGuid();
        var sceneId = "scene0000001";
        var path = store.GetPath(sceneId);
        int changes = 0;
        store.Changed += id => {
            if (id == sceneId) changes++;
        };

        for (int i = 1; i <= 50; i++)
            Assert.True(store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(i))));

        Assert.Equal(50, changes);
        Assert.False(File.Exists(path));

        var loaded = store.Load(sceneId);
        Assert.Equal(50, loaded[varId].Signal.AsNumber());
        // Mutating caller dictionary must not affect cached state.
        loaded[varId] = ParameterValue.FromSignal(DriverValue.FromNumber(999));
        Assert.Equal(50, store.Load(sceneId)[varId].Signal.AsNumber());

        // ReadRawBytes before flush must match the bytes written by Flush byte-for-byte.
        var preFlushBytes = store.ReadRawBytes(sceneId);
        Assert.NotNull(preFlushBytes);
        Assert.True(store.Flush());
        Assert.True(File.Exists(path));
        Assert.Equal(preFlushBytes, File.ReadAllBytes(path));

        // Duplicate identical value is a no-op and does not fire Changed.
        Assert.False(store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(50))));
        Assert.Equal(50, changes);
    }

    [Fact]
    public async Task VariableOverrideStore_DebounceTimerFlushesAutomatically() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromMilliseconds(40));
        var varId = Guid.NewGuid();
        var sceneId = "scene0000002";
        var path = store.GetPath(sceneId);

        store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(42)));
        Assert.False(File.Exists(path));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!File.Exists(path) && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.True(File.Exists(path));
        using var reader = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        Assert.Equal(42, reader.Load(sceneId)[varId].Signal.AsNumber());
    }

    [Fact]
    public void VariableOverrideStore_DisposeFlushesPendingWrites() {
        var varId = Guid.NewGuid();
        var sceneId = "scene0000003";
        string path;
        using (var store = new VariableOverrideStore(_dir, TimeSpan.FromHours(1))) {
            path = store.GetPath(sceneId);
            store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(7)));
            Assert.False(File.Exists(path));
        }

        Assert.True(File.Exists(path));
        using var reopened = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        Assert.Equal(7, reopened.Load(sceneId)[varId].Signal.AsNumber());
    }

    [Fact]
    public void VariableOverrideStore_ClearAndDeletePreventStaleResurrection() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        var varId = Guid.NewGuid();
        var sceneA = "scene0000004";
        var sceneB = "scene0000005";

        store.SetValue(sceneA, varId, ParameterValue.FromSignal(DriverValue.FromNumber(1)));
        Assert.True(store.Flush(sceneA));
        Assert.True(File.Exists(store.GetPath(sceneA)));

        // Pending edit followed by Clear must delete file on flush and return null raw bytes immediately.
        store.SetValue(sceneA, varId, ParameterValue.FromSignal(DriverValue.FromNumber(2)));
        store.Clear(sceneA);
        Assert.Empty(store.Load(sceneA));
        Assert.Null(store.ReadRawBytes(sceneA));
        Assert.True(store.Flush(sceneA));
        Assert.False(File.Exists(store.GetPath(sceneA)));

        // Pending edit followed by Delete must never resurrect the file.
        store.SetValue(sceneB, varId, ParameterValue.FromSignal(DriverValue.FromNumber(3)));
        store.Delete(sceneB);
        Assert.Empty(store.Load(sceneB));
        Assert.True(store.Flush(sceneB));
        Assert.False(File.Exists(store.GetPath(sceneB)));
    }

    [Fact]
    public void VariableOverrideStore_DuplicateReflectsUnflushedInMemoryState() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        var varId = Guid.NewGuid();
        var source = "scene0000006";
        var target = "scene0000007";
        var cleared = "scene0000008";

        store.SetValue(source, varId, ParameterValue.FromSignal(DriverValue.FromNumber(12.5)));
        store.Duplicate(source, target);
        Assert.Equal(12.5, store.Load(target)[varId].Signal.AsNumber());
        Assert.True(File.Exists(store.GetPath(target)));

        // Pending Clear on source must prevent copying stale disk file.
        Assert.True(store.Flush(source));
        store.Clear(source);
        store.Duplicate(source, cleared);
        Assert.False(File.Exists(store.GetPath(cleared)));
        Assert.Empty(store.Load(cleared));
    }

    [Fact]
    public void VariableOverrideStore_WriteFailureRaisesEventAndRetainsDirtyState() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromHours(1));
        var sceneId = "scene0000009";
        var varId = Guid.NewGuid();
        // Block File.Move by creating a directory at the target file path.
        Directory.CreateDirectory(store.GetPath(sceneId));

        string? failedScene = null;
        Exception? failedEx = null;
        store.WriteFailed += (id, ex) => {
            failedScene = id;
            failedEx = ex;
        };

        store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(99)));
        Assert.False(store.Flush(sceneId));
        Assert.Equal(sceneId, failedScene);
        Assert.NotNull(failedEx);
        // Value remains readable from in-memory cache.
        Assert.Equal(99, store.Load(sceneId)[varId].Signal.AsNumber());

        // Once obstacle is removed, retry flush succeeds.
        Directory.Delete(store.GetPath(sceneId));
        Assert.True(store.Flush(sceneId));
        Assert.True(File.Exists(store.GetPath(sceneId)));
    }

    [Fact]
    public async Task VariableOverrideStore_ConcurrentReadsAndWritesStayConsistent() {
        using var store = new VariableOverrideStore(_dir, TimeSpan.FromMilliseconds(5));
        var sceneId = "scene000000a";
        var varId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        var writer = Task.Run(() => {
            for (int i = 0; i < 200; i++)
                store.SetValue(sceneId, varId, ParameterValue.FromSignal(DriverValue.FromNumber(i)));
        });
        var reader = Task.Run(() => {
            while (!cts.IsCancellationRequested) {
                var map = store.Load(sceneId);
                if (map.TryGetValue(varId, out var value))
                    Assert.True(value.Signal.AsNumber() is >= 0 and < 200);
                _ = store.ReadRawBytes(sceneId);
            }
        });
        var flusher = Task.Run(() => {
            while (!cts.IsCancellationRequested)
                store.Flush(sceneId);
        });

        await writer;
        cts.Cancel();
        await Task.WhenAll(reader, flusher);

        Assert.True(store.Flush());
        Assert.Equal(199, store.Load(sceneId)[varId].Signal.AsNumber());
    }

    [Fact]
    public async Task WallpaperPackageService_BakeOverridesWithExternalFileAndPrefabExternalFile_ExportsCleanly() {
        var registry = TestRegistry.CreateCore();
        var services = new AssetServices(new AssetLibrary(_dir, registry), registry);
        var scenes = new SceneLibrary(_dir, registry);
        var baseImg = PutFile("base.png", [1, 2, 3, 4]);
        var overrideImg = PutFile("override.png", [5, 6, 7, 8]);
        var prefabImg = PutFile("prefab.png", [9, 10, 11, 12]);

        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "ext-prefab", TestRegistry.CreateDocument(registry,
            root => root.Children.Add(new MediaElement { Source = new FileReference.External(prefabImg) })));
        services.Prefabs.Save(prefab);

        var imageConstraint = MediaFiles.Visual;
        var varId = Guid.NewGuid();
        var doc = TestRegistry.CreateDocument(registry, root => {
            var media = new MediaElement();
            media.Drivers.For("source").Operations = [new VariableDriver(varId)];
            root.Children.Add(media);
            root.Children.Add(new PrefabElement { PrefabId = prefab.Id });
        });
        doc.Variables.Add(new SceneVariable(varId) {
            Name = "bg",
            Kind = DriverValueKind.Resource,
            IsExposed = true,
            Value = DriverValue.FromResource(imageConstraint, new FileReference.External(baseImg))
        });
        var scene = scenes.Add("baked-ext", doc);

        scenes.Overrides.SetValue(scene.Id, varId,
            ParameterValue.FromSignal(DriverValue.FromResource(imageConstraint, new FileReference.External(overrideImg))));
        Assert.True(scenes.Overrides.Flush());

        var packages = new WallpaperPackageService(scenes, services.Library, services.Prefabs);
        var zipPath = Path.Combine(_dir, "baked.zip");
        await packages.ExportAsync(scene.Id, zipPath, new PackageExportOptions(BakeOverrides: true), default);

        using var zip = ZipFile.OpenRead(zipPath);
        var manifestEntry = zip.GetEntry(WallpaperPackage.ManifestEntry)!;
        using var ms = new MemoryStream();
        using (var s = manifestEntry.Open()) s.CopyTo(ms);
        var manifest = JsonSerializer.Deserialize<PackageManifest>(ms.ToArray())!;
        // Must contain override.png and prefab.png (2 distinct hashes), NOT base.png.
        Assert.Equal(2, manifest.Assets.Length);
        var names = manifest.Assets.Select(a => a.Name).Order().ToArray();
        Assert.Equal(["override.png", "prefab.png"], names);

        // Exported scene JSON must have zero remaining $file references.
        var sceneEntry = zip.GetEntry(WallpaperPackage.SceneEntry)!;
        using var sms = new MemoryStream();
        using (var s = sceneEntry.Open()) s.CopyTo(sms);
        var sceneJson = JsonNode.Parse(sms.ToArray())!.ToJsonString();
        Assert.DoesNotContain("\"$file\"", sceneJson);
    }

    [Fact]
    public async Task CoversFollowSceneLifetimeAndRequireExplicitExport() {
        var registry = TestRegistry.CreateCore();
        var library = new SceneLibrary(_dir, registry);
        var scene = library.Add("Cover", TestRegistry.CreateDocument(registry));
        var covers = library.Covers;
        var automatic = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        var custom = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        covers.Save(scene.Id, automatic, false);
        covers.Seed(scene.Id, custom);
        Assert.Equal(automatic, await covers.ReadAsync(scene.Id, default));
        covers.Save(scene.Id, custom, true);
        covers.Save(scene.Id, automatic, false);
        library.UpdateMetadata(scene.Id, " New title ", " Author ", " Description ");
        var copy = library.Duplicate(scene.Id);
        Assert.Equal("New title", library.GetPreset(scene.Id).Name);
        Assert.Equal("Author", copy.Author);
        Assert.Equal("Description", copy.Description);
        Assert.Equal(automatic, await covers.ReadAsync(scene.Id, default, automaticOnly: true));
        Assert.Equal(custom, await covers.ReadAsync(scene.Id, default));
        covers.RestoreAutomatic(scene.Id);
        Assert.Equal(automatic, await covers.ReadAsync(scene.Id, default));
        Assert.Equal(custom, await covers.ReadAsync(copy.Id, default));

        var packages = new WallpaperPackageService(library, new AssetLibrary(_dir, registry), new PrefabLibrary(_dir, registry));
        var path = Path.Combine(_dir, "private.zip");
        await packages.ExportAsync(copy.Id, path, new(), default);
        using (var zip = ZipFile.OpenRead(path))
            Assert.Null(zip.GetEntry(WallpaperPackage.CoverEntry));
        path = Path.Combine(_dir, "shared.zip");
        await packages.ExportAsync(copy.Id, path, new(copy.Author, copy.Description, custom), default);
        var imported = await packages.ImportAsync(path, new(), default);
        var reopened = new SceneLibrary(_dir, registry).GetPreset(imported.Id);
        Assert.Equal(copy.Author, reopened.Author);
        Assert.Equal(copy.Description, reopened.Description);
        covers.Save(imported.Id, automatic, false);
        Assert.Equal(custom, await covers.ReadAsync(imported.Id, default));
        Assert.True(library.Delete(copy.Id));
        covers.Seed(copy.Id, automatic);
        Assert.Null(await covers.ReadAsync(copy.Id, default));
    }

    [Fact]
    public async Task DisplayTopologyView_OnCoverInvalidated_MarshalsFromBackgroundThread() {
        var view = new DisplayTopologyView();
        var method = typeof(DisplayTopologyView).GetMethod("OnCoverInvalidated", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        // Calling from a background thread must post to UIThread rather than throwing invalid-thread access.
        var ex = await Task.Run(() => Record.Exception(() => method!.Invoke(view, [null])));
        Assert.Null(ex);
    }
}
