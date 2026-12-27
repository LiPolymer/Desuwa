using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.AudioVisualizer;
using Desuwa.CorePlugin.Elements.NowPlaying;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class QcFrameworkCorePluginTests {
    [Fact]
    public void FolderViewInternalLayoutFields_AreExcludedFromNewParameterCandidates_ButPreservedWhenAlreadyDeclared() {
        var registry = TestRegistry.CreateCore();
        var folder = new FolderViewElement { Name = "Folder" };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(folder));

        var candidates = ParameterCatalog.Candidates(doc, registry);
        Assert.DoesNotContain(candidates, c => c.Field?.Id == "order" && c.Element == folder);
        Assert.DoesNotContain(candidates, c => c.Field?.Id == "positions" && c.Element == folder);
        Assert.DoesNotContain(candidates, c => c.Field?.Id == "columnWidths" && c.Element == folder);
        Assert.Contains(candidates, c => c.Field?.Id == "mode" && c.Element == folder);

        var orderTarget = $"element:{folder.Id:D}/field:order";
        doc.Parameters = doc.Parameters.Add(new ParameterDefinition(Guid.NewGuid(), "LegacyOrder", "", orderTarget));

        var withDeclared = ParameterCatalog.Candidates(doc, registry);
        Assert.Contains(withDeclared, c => c.Target == orderTarget);
    }

    [Fact]
    public void FolderViewAndVideoVisibilityPredicates_ReflectModeSortMuteAndSyncGroup() {
        var registry = TestRegistry.CreateCore();
        var folder = new FolderViewElement { Mode = FolderViewMode.Desktop, Sort = FolderSort.Manual };
        var iconSizeField = TestRegistry.FindField<int>(registry, typeof(FolderViewElement), "iconSize");
        var autoArrangeField = TestRegistry.FindField<bool>(registry, typeof(FolderViewElement), "autoArrange");
        var snapToGridField = TestRegistry.FindField<bool>(registry, typeof(FolderViewElement), "snapToGrid");
        var descendingField = TestRegistry.FindField<bool>(registry, typeof(FolderViewElement), "descending");

        Assert.True(iconSizeField.Visible?.Invoke(folder));
        Assert.True(autoArrangeField.Visible?.Invoke(folder));
        Assert.True(snapToGridField.Visible?.Invoke(folder));
        Assert.False(descendingField.Visible?.Invoke(folder));

        folder.Mode = FolderViewMode.Details;
        folder.Sort = FolderSort.Name;
        Assert.False(iconSizeField.Visible?.Invoke(folder));
        Assert.False(autoArrangeField.Visible?.Invoke(folder));
        Assert.False(snapToGridField.Visible?.Invoke(folder));
        Assert.True(descendingField.Visible?.Invoke(folder));

        var video = new MediaElement { Source = new Desuwa.Framework.Assets.FileReference.External("clip.mp4"), IsMuted = true, SyncGroup = string.Empty };
        var volumeField = TestRegistry.FindField<double>(registry, typeof(MediaElement), "volume");
        var speedField = TestRegistry.FindField<double>(registry, typeof(MediaElement), "playbackSpeed");

        Assert.False(volumeField.Visible?.Invoke(video));
        Assert.True(speedField.Visible?.Invoke(video));

        video.IsMuted = false;
        video.SyncGroup = "wall-sync";
        Assert.True(volumeField.Visible?.Invoke(video));
        Assert.False(speedField.Visible?.Invoke(video));
    }

    [Fact]
    public void PrimaryModeStyleAndLayoutRegistrations_SupportMultiTargetInspectors() {
        var registry = TestRegistry.CreateCore();
        Assert.NotNull(registry[typeof(FolderViewElement)].GetInspector(multi: true));
        Assert.NotNull(registry[typeof(AudioVisualizerElement)].GetInspector(multi: true));
        Assert.NotNull(registry[typeof(NowPlayingElement)].GetInspector(multi: true));
    }
}
