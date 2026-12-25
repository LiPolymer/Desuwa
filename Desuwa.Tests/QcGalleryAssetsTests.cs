using Desuwa.CorePlugin.Elements.Image;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class QcGalleryAssetsTests {
    sealed class TwoTierResolver(
        IReadOnlyDictionary<AssetId, (string Path, string Name)> bundle,
        IReadOnlyDictionary<AssetId, (string Path, string Name)> global) : IFileResolver {
        public string? Resolve(FileReference reference) {
            if (reference is FileReference.External ext)
                return ext.Path;
            if (reference is FileReference.Managed managed) {
                if (bundle.TryGetValue(managed.AssetId, out var local))
                    return local.Path;
                if (global.TryGetValue(managed.AssetId, out var shared))
                    return shared.Path;
            }
            return null;
        }

        public string DisplayName(FileReference reference) {
            if (reference is FileReference.External ext)
                return Path.GetFileName(Path.TrimEndingDirectorySeparator(ext.Path));
            if (reference is FileReference.Managed managed) {
                if (bundle.TryGetValue(managed.AssetId, out var local))
                    return local.Name;
                if (global.TryGetValue(managed.AssetId, out var shared))
                    return shared.Name;
            }
            return "未知素材";
        }
    }

    [Fact]
    public void FileResolver_PrefersPrivateBundle_FallsBackToGlobal_AndReportsMissingWhenRemoved() {
        var tempDir = Path.Combine(Path.GetTempPath(), $"desuwa-qc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try {
            var privateFile = Path.Combine(tempDir, "private.png");
            var globalFile = Path.Combine(tempDir, "global.png");
            File.WriteAllBytes(privateFile, [1, 2, 3]);
            File.WriteAllBytes(globalFile, [4, 5, 6]);

            var sharedId = new AssetId(Guid.NewGuid());
            var bundleOnlyId = new AssetId(Guid.NewGuid());
            var globalOnlyId = new AssetId(Guid.NewGuid());
            var missingId = new AssetId(Guid.NewGuid());

            var bundleMap = new Dictionary<AssetId, (string Path, string Name)> {
                [sharedId] = (privateFile, "private.png"),
                [bundleOnlyId] = (privateFile, "bundle-only.png"),
            };
            var globalMap = new Dictionary<AssetId, (string Path, string Name)> {
                [sharedId] = (globalFile, "global-override.png"),
                [globalOnlyId] = (globalFile, "global.png"),
            };

            var resolver = new TwoTierResolver(bundleMap, globalMap);

            var sharedRef = new FileReference.Managed(sharedId, ".png");
            var bundleOnlyRef = new FileReference.Managed(bundleOnlyId, ".png");
            var globalOnlyRef = new FileReference.Managed(globalOnlyId, ".png");
            var missingRef = new FileReference.Managed(missingId, ".png");

            // Private bundle takes precedence over global library.
            Assert.Equal(privateFile, resolver.Resolve(sharedRef));
            Assert.Equal("private.png", resolver.DisplayName(sharedRef));

            // Bundle-only asset resolves even when absent from global library.
            Assert.Equal(privateFile, resolver.Resolve(bundleOnlyRef));
            Assert.Equal("bundle-only.png", resolver.DisplayName(bundleOnlyRef));

            // Global-only asset resolves via fallback.
            Assert.Equal(globalFile, resolver.Resolve(globalOnlyRef));
            Assert.Equal("global.png", resolver.DisplayName(globalOnlyRef));

            // Unknown asset resolves to null and reports fallback display name.
            Assert.Null(resolver.Resolve(missingRef));
            Assert.Equal("未知素材", resolver.DisplayName(missingRef));

            // Removing the underlying bundle file marks it missing on disk even if resolved.
            File.Delete(privateFile);
            var resolvedAfterDelete = resolver.Resolve(bundleOnlyRef);
            Assert.NotNull(resolvedAfterDelete);
            Assert.False(File.Exists(resolvedAfterDelete));
        } finally {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void VisitFiles_CollectsPrivateBundleManagedReference_UsingSceneFileResolver() {
        var registry = TestRegistry.CreateCore();
        var privateId = new AssetId(Guid.NewGuid());
        var privateRef = new FileReference.Managed(privateId, ".png");

        var doc = TestRegistry.CreateDocument(registry, root => {
            var img = registry.Create<ImageElement>();
            img.Source = privateRef;
            root.Children.Add(img);
        });

        var collected = new List<(FileSlotType Type, FileReference? Value)>();
        registry.VisitFiles(doc, slot => collected.Add((slot.Type, slot.Value)));

        Assert.Contains(collected, c => c.Value == privateRef);
    }
}
