using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Image;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class ContentGraphAndCloneTests {
    [Fact]
    public void CloneContext_RegeneratesInternalIds_RemapsInScopeRefs_PreservesExternalRefs_AndContentGraphDeduplicates() {
        var registry = TestRegistry.CreateCore();

        var outOfScopeVarId = Guid.NewGuid();
        var assetId = new AssetId(Guid.NewGuid());
        var prefabId = Guid.NewGuid();

        var inScopeVar = new SceneVariable {
            Name = "InScopeOpacity",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(0.6)
        };
        var inScopeVarId = inScopeVar.Id;

        // Container subtree with FreeArrangement + FreePlacement + BackgroundModifier (gradient BrushModel with stops) + ImageElement + PrefabElement
        var subtree = registry.Create<ContainerElement>();
        subtree.Name = "Card";
        var freeLayout = registry.Create<FreeArrangement>();
        registry.SelectArrangement(subtree, registry[freeLayout]);

        var bg = new BackgroundModifier();
        var stop1Key = Guid.NewGuid();
        var stop2Key = Guid.NewGuid();
        bg.BrushModel.Value = new LinearSpec(
            [new ColorStop(0, Colors.Red, stop1Key), new ColorStop(1, Colors.Blue, stop2Key)],
            new Point(0, 0), new Point(1, 1));
        // Driver on first stop referencing in-scope variable.
        bg.BrushModel.Stops.Items[0].Drivers.For("offset").Operations = [new VariableDriver(inScopeVarId)];
        subtree.Modifiers.Add(bg);

        var image = registry.Create<ImageElement>();
        image.Name = "Cover";
        image.Source = new FileReference.Managed(assetId, ".png");
        // Driver on opacity referencing out-of-scope variable (not in doc.Variables).
        var imageOpacity = new OpacityModifier { Opacity = 0.8 };
        imageOpacity.Drivers.For("opacity").Operations = [new VariableDriver(outOfScopeVarId)];
        image.Modifiers.Add(imageOpacity);

        subtree.Children.Add(image);
        var placement = ((FreeArrangement)subtree.Arrangement).GetPlacement(image);
        placement.Left = 42;
        placement.Top = 24;

        // Second element referencing same asset ID + nested prefab ID to test deduplication.
        var image2 = registry.Create<ImageElement>();
        image2.Name = "CoverDuplicate";
        image2.Source = new FileReference.Managed(assetId, ".png");
        subtree.Children.Add(image2);

        var nestedPrefab = new PrefabElement { Name = "Badge", PrefabId = prefabId };
        subtree.Children.Add(nestedPrefab);

        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(subtree));
        doc.Variables.Add(inScopeVar);
        // Notice outOfScopeVarId is deliberately NOT in doc.Variables so CloneSubtreeWithVariables treats it as external!

        // 1. Verify ContentGraph discovers asset, variable, and prefab references without duplicates.
        var collectedAssets = ContentGraph.CollectAssetIds(doc, registry);
        Assert.Equal([assetId], collectedAssets);

        var collectedVars = ContentGraph.CollectVariableIds(subtree, registry);
        Assert.Equal(new HashSet<Guid> { inScopeVarId, outOfScopeVarId }, collectedVars);

        var collectedPrefabs = ContentGraph.CollectPrefabIds(subtree, registry);
        Assert.Equal(new HashSet<Guid> { prefabId }, collectedPrefabs);

        // 2. Clone subtree with in-scope variables.
        var cloner = new CloneContext(registry);
        var (clonedRoot, clonedVars) = cloner.CloneSubtreeWithVariables(doc, subtree);
        var clonedContainer = Assert.IsType<ContainerElement>(clonedRoot);

        // Internal element IDs regenerated
        Assert.NotEqual(subtree.Id, clonedContainer.Id);
        var clonedImage = clonedContainer.Children.OfType<ImageElement>().First(i => i.Name == "Cover");
        Assert.NotEqual(image.Id, clonedImage.Id);

        // Internal modifier IDs regenerated
        var clonedBg = clonedContainer.Modifiers.OfType<BackgroundModifier>().Single();
        Assert.NotEqual(bg.Id, clonedBg.Id);

        // Internal BrushStopModel IDs regenerated
        Assert.Equal(2, clonedBg.BrushModel.Stops.Items.Count);
        Assert.NotEqual(stop1Key, clonedBg.BrushModel.Stops.Items[0].Id!.Value);
        Assert.NotEqual(stop2Key, clonedBg.BrushModel.Stops.Items[1].Id!.Value);

        // Placement copied to cloned child ID
        var clonedLayout = Assert.IsType<FreeArrangement>(clonedContainer.Arrangement);
        var clonedPlacement = clonedLayout.GetPlacement(clonedImage);
        Assert.Equal(42, clonedPlacement.Left);
        Assert.Equal(24, clonedPlacement.Top);

        // In-scope variable cloned with fresh ID and driver remapped
        var clonedInScopeVar = Assert.Single(clonedVars);
        Assert.NotEqual(inScopeVarId, clonedInScopeVar.Id);
        var clonedStopDriver = Assert.Single(clonedBg.BrushModel.Stops.Items[0].Drivers.Get("offset"));
        Assert.Equal(clonedInScopeVar.Id, clonedStopDriver.VariableId);

        // Out-of-scope variable reference remained intact
        var clonedOpacity = clonedImage.Modifiers.OfType<OpacityModifier>().Single();
        var clonedExtDriver = Assert.Single(clonedOpacity.Drivers.Get("opacity"));
        Assert.Equal(outOfScopeVarId, clonedExtDriver.VariableId);

        // Asset and prefab references remained intact
        Assert.Equal(new FileReference.Managed(assetId, ".png"), clonedImage.Source);
        var clonedNestedPrefab = clonedContainer.Children.OfType<PrefabElement>().Single();
        Assert.Equal(prefabId, clonedNestedPrefab.PrefabId);
    }
}
