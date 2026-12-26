using Desuwa.CorePlugin.Elements.Image;
using Desuwa.Framework.Assets;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class QcGalleryAssetsTests {
    static readonly byte[] MinimalPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aK1cAAAAASUVORK5CYII=");

    [Fact]
    public async Task ScopedAssetServices_AndMediaCollect_PreferBundle_FallbackToGlobal_AndReportMissing() {
        var tempDir = Path.Combine(Path.GetTempPath(), $"desuwa-qc-{Guid.NewGuid():N}");
        var globalDir = Path.Combine(tempDir, "global");
        var bundleDir = Path.Combine(tempDir, "bundle");
        var srcDir = Path.Combine(tempDir, "src");
        Directory.CreateDirectory(globalDir);
        Directory.CreateDirectory(bundleDir);
        Directory.CreateDirectory(srcDir);

        try {
            var registry = TestRegistry.CreateCore();
            var globalAssets = new AssetLibrary(globalDir, registry);
            var globalPrefabs = new PrefabLibrary(globalDir, registry);
            var bundle = new SceneBundle("test-scene", bundleDir, registry);

            var privateSrc = Path.Combine(srcDir, "private.png");
            var globalSrc = Path.Combine(srcDir, "global.png");
            await File.WriteAllBytesAsync(privateSrc, MinimalPng);
            await File.WriteAllBytesAsync(globalSrc, MinimalPng);

            var bundleRef = await bundle.Assets.ImportAsync(privateSrc, CancellationToken.None);
            var globalRef = await globalAssets.ImportAsync(globalSrc, CancellationToken.None);

            using var scoped = new ScopedAssetServices(bundle, globalAssets, globalPrefabs);

            // Bundle-only asset resolves through production ScopedAssetServices even when absent from global AssetLibrary.
            Assert.Null(globalAssets.Resolve(bundleRef));
            var resolvedBundlePath = scoped.Resolve(bundleRef);
            Assert.NotNull(resolvedBundlePath);
            Assert.True(File.Exists(resolvedBundlePath));
            Assert.Equal("private.png", scoped.DisplayName(bundleRef));

            // Global-only asset falls back cleanly.
            var resolvedGlobalPath = scoped.Resolve(globalRef);
            Assert.NotNull(resolvedGlobalPath);
            Assert.True(File.Exists(resolvedGlobalPath));
            Assert.Equal("global.png", scoped.DisplayName(globalRef));

            // MediaReference.Collect resolves both bundle and global assets without false Missing flags.
            var doc = TestRegistry.CreateDocument(registry, root => {
                var imgBundle = registry.Create<ImageElement>();
                imgBundle.Source = bundleRef;
                var imgGlobal = registry.Create<ImageElement>();
                imgGlobal.Source = globalRef;
                root.Children.Add(imgBundle);
                root.Children.Add(imgGlobal);
            });

            var collected = MediaReference.Collect(registry, doc, scoped);
            Assert.Equal(2, collected.Length);
            Assert.All(collected, r => Assert.False(r.Missing));

            // Removing the underlying bundle file must still report Missing = true.
            File.Delete(resolvedBundlePath!);
            var afterDelete = MediaReference.Collect(registry, doc, scoped);
            var bundleMedia = Assert.Single(afterDelete, r => r.Source == bundleRef);
            var globalMedia = Assert.Single(afterDelete, r => r.Source == globalRef);
            Assert.True(bundleMedia.Missing);
            Assert.False(globalMedia.Missing);
        } finally {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
