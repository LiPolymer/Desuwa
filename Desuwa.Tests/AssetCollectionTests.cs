using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class AssetCollectionTests : IDisposable {
    readonly string _dir = Directory.CreateTempSubdirectory("desuwa-assets-").FullName;
    readonly PluginRegistry _registry = TestRegistry.CreateCore();
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task NamedMembershipSurvivesRenameRestartAndRejectsCyclesAtomically() {
        var library = new AssetLibrary(_dir, _registry);
        var group = await library.CreateGroupAsync(null, "photos", default);
        var file = Path.Combine(_dir, "a.png");
        File.WriteAllText(file, "first");
        var photo = await library.ImportAsync(file, default, groupId: group);
        var movie = new FileReference.External("film.mp4");
        var inner = await library.SaveCollectionAsync(null, "inner", [new ResourceCollection.Query(group), movie], default);
        var child = new ResourceCollection.Named(inner);
        var outer = await library.SaveCollectionAsync(null, "outer", [child, photo, child], default);
        var root = new ResourceCollection.Named(outer);
        await Assert.ThrowsAsync<IOException>(() => library.SaveCollectionAsync(inner, "cycle", [root], default));
        await Assert.ThrowsAsync<IOException>(() => library.SaveCollectionAsync(inner, "self", [child], default));
        await Assert.ThrowsAsync<IOException>(() => library.DeleteCollectionAsync(inner, default));
        await library.SaveCollectionAsync(outer, "renamed", [child, photo, child], default);
        var reopened = new AssetLibrary(_dir, _registry);
        Assert.Equal("renamed", reopened.Describe(root));
        Assert.Equal("inner", reopened.Describe(child));
        var services = new AssetServices(reopened, _registry);
        Assert.Equal(new FileReference[] { photo, movie, photo, photo, movie }, await root.ResolveAsync(MediaFiles.Visual, services, default));
        Assert.Equal(new FileReference[] { photo, photo, photo }, await root.ResolveAsync(MediaFiles.Image, services, default));
        await reopened.DeleteCollectionAsync(outer, default);
        Assert.Empty(await root.ResolveAsync(MediaFiles.Visual, services, default));
        Assert.NotNull(reopened.Find(photo.AssetId));
    }

    [Fact]
    public async Task DepthIsBoundedInBothParentAndChildEdits() {
        var library = new AssetLibrary(_dir, _registry);
        var leaf = await library.SaveCollectionAsync(null, "0", [new FileReference.External("first.jpg")], default);
        var id = leaf;
        for (int i = 1; i < ResourceCollection.MaxDepth; i++)
            id = await library.SaveCollectionAsync(null, i.ToString(), [new ResourceCollection.Named(id)], default);
        await Assert.ThrowsAsync<IOException>(() => library.SaveCollectionAsync(null, "too deep", [new ResourceCollection.Named(id)], default));
        var extra = await library.SaveCollectionAsync(null, "extra", [new FileReference.External("second.jpg")], default);
        await Assert.ThrowsAsync<IOException>(() => library.SaveCollectionAsync(leaf, "leaf", [new ResourceCollection.Named(extra)], default));
        var items = await new ResourceCollection.Named(id).ResolveAsync(MediaFiles.Image, new AssetServices(library, _registry), default);
        Assert.Equal(new FileReference.External("first.jpg"), Assert.Single(items));
    }

    [Fact]
    public void MediaConsumesImageCollectionsWithoutAnAdapterAndPreservesItsFileBase() {
        var baseFile = new FileReference.External("base.mp4");
        var slides = new ResourceCollection.Snapshot([new FileReference.External("a.png")]);
        var album = new SceneVariable { Kind = DriverValueKind.Resource,
            Value = DriverValue.FromResource(ResourceConstraint.CollectionOf(MediaFiles.Image), slides) };
        var read = new VariableDriver(album.Id);
        var media = new MediaElement { Source = baseFile };
        media.Drivers.For("source").Operations = [read];
        var doc = TestRegistry.CreateDocument(_registry, root => root.Children.Add(media));
        doc.Variables.Add(album);
        using var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        Assert.True(surface.TryGetDriverResult(media, read.Id, out var result));
        Assert.Null(result.Issue);
        Assert.Equal(slides, result.Output.AsResource());
        Assert.Equal(baseFile, media.Source);
        Assert.Equal(ResourceCompatibility.Incompatible, MediaFiles.Media.AcceptsOutput(ResourceConstraint.CollectionOf(MediaFiles.Video)));
        Assert.False(MediaFiles.Image.MayAccept(slides));
    }

    [Fact]
    public void CollectionVariableIsAResourceUntilTheSequenceConsumesIt() {
        var a = new FileReference.External("a.png");
        var b = new FileReference.External("b.png");
        var type = ResourceConstraint.CollectionOf(MediaFiles.Image);
        var value = new SceneVariable { Name = "playlist", Kind = DriverValueKind.Resource,
            Value = DriverValue.FromResource(type, new ResourceCollection.Snapshot([a, b])) };
        var media = new MediaElement { Source = b };
        var read = new VariableDriver(value.Id);
        var sequence = _registry.Create<ResourceSequenceDriver>();
        media.Drivers.For("source").Operations = [read, sequence];
        var doc = TestRegistry.CreateDocument(_registry, root => root.Children.Add(media));
        doc.Variables.Add(value);
        var codec = new SceneSerializer(_registry);
        var restored = codec.Deserialize(codec.Serialize(doc));
        var owner = Assert.IsType<MediaElement>(Assert.Single(((IContainer)restored.Root).Children));
        var input = Assert.Single(restored.Variables);
        Assert.Equal(type, input.Value.Constraint);
        Assert.False(MediaFiles.Visual.MayAccept(input.Value.AsResource()));
        Assert.False(type.MayAccept(a));
        using var session = SceneSession.CreateIsolated(restored, _registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        void Check(FileReference? expected) {
            Assert.True(surface.TryGetDriverResult(owner, read.Id, out var before));
            Assert.Null(before.Issue);
            Assert.Equal(input.Value, before.Output);
            Assert.True(surface.TryGetDriverResult(owner, sequence.Id, out var after));
            Assert.Null(after.Issue);
            Assert.Equal(expected, after.Output.AsResource());
            Assert.Equal(MediaFiles.Media, after.Output.Constraint);
            Assert.Equal(b, owner.Source);
        }
        Check(a);
        input.Value = DriverValue.FromResource(type, new ResourceCollection.Snapshot([b]));
        Check(b);
        input.Value = DriverValue.FromResource(type, new ResourceCollection.Snapshot([]));
        Check(null);
        input.Value = DriverValue.FromResource(type, null);
        Check(null);
    }
}
