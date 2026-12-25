using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin;
using Desuwa.CorePlugin.Elements.Folder;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed partial class Wave3RegressionTests {
    static readonly FileSlotType TestImageSlot = TestRegistry.CreateImageSlot();

    sealed partial class ConditionalRefElement : Element {
        [ObservableProperty] public partial bool UseFile { get; set; }
        [ObservableProperty] public partial FileReference? Source { get; set; }
        [ObservableProperty] public partial AssetId? IconAsset { get; set; }
    }

    sealed class ConditionalRefPlugin : IPlugin {
        public string Id => "desuwa.tests.wave3";

        public void Register(PluginBuilder builder) {
            builder.Element<ConditionalRefElement>("conditional-ref")
                .Field("useFile", "Use File", Properties.Boolean, false,
                    static m => m.UseFile, static (m, v) => m.UseFile = v)
                .Field("source", "Source", Properties.File(TestImageSlot), null,
                    static m => m.Source, static (m, v) => m.Source = v,
                    when: static m => m.UseFile)
                .Field("iconAsset", "Icon Asset", Properties.Asset("icon"), null,
                    static m => m.IconAsset, static (m, v) => m.IconAsset = v);
        }
    }

    [Fact]
    public void FolderViewElement_DefaultEmptyPath_IsValidAndRoundtripsThroughSceneSerializer() {
        var registry = TestRegistry.CreateCore();
        var folder = registry.Create<FolderViewElement>();
        var pathField = TestRegistry.FindField<string>(registry, typeof(FolderViewElement), "path");
        Assert.Equal(string.Empty, folder.Path);
        Assert.True(pathField.Accepts(string.Empty));
        Assert.False(pathField.Accepts("relative/not-absolute"));

        var serializer = new SceneSerializer(registry);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(folder));
        var restored = serializer.Deserialize(serializer.Serialize(doc));
        var restoredFolder = Assert.IsType<FolderViewElement>(Assert.Single(((IContainer)restored.Root).Children));
        Assert.Equal(string.Empty, restoredFolder.Path);
    }

    [Fact]
    public void ContentGraphAndSceneFiles_SkipDormantConditionalFileReferences() {
        var loader = new PluginLoader();
        loader.Load(new Desuwa.Framework.Prefabs.PrefabPlugin());
        loader.Load(new Desuwa.Framework.Scene.MissingContentPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin(TimeProvider.System));
        loader.Load(new ConditionalRefPlugin());
        var registry = loader.Registry;

        var staleAsset = new AssetId(Guid.NewGuid());
        var elem = new ConditionalRefElement {
            UseFile = false,
            Source = new FileReference.Managed(staleAsset, ".png")
        };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(elem));

        // Dormant: UseFile == false -> Persist returns false -> must NOT report stale reference or file slot.
        Assert.Empty(ContentGraph.CollectAssetIds(doc, registry));
        var dormantSlots = new List<FileSlot>();
        registry.VisitFiles(doc, dormantSlots.Add);
        Assert.Empty(dormantSlots);

        // Active: UseFile == true -> Persist returns true -> MUST report reference and file slot.
        elem.UseFile = true;
        Assert.Equal([staleAsset], ContentGraph.CollectAssetIds(doc, registry));
        var activeSlots = new List<FileSlot>();
        registry.VisitFiles(doc, activeSlots.Add);
        Assert.Single(activeSlots);
    }

    [Fact]
    public void CloneContext_ExternalIdRemap_RemapsAssetAndFileManagedIds() {
        var loader = new PluginLoader();
        loader.Load(new ConditionalRefPlugin());
        var registry = loader.Registry;

        var oldFileAsset = new AssetId(Guid.NewGuid());
        var newFileAsset = new AssetId(Guid.NewGuid());
        var oldIconAsset = new AssetId(Guid.NewGuid());
        var newIconAsset = new AssetId(Guid.NewGuid());

        var map = new Dictionary<Guid, Guid> {
            [oldFileAsset.Value] = newFileAsset.Value,
            [oldIconAsset.Value] = newIconAsset.Value
        };

        var elem = new ConditionalRefElement {
            UseFile = true,
            Source = new FileReference.Managed(oldFileAsset, ".png"),
            IconAsset = oldIconAsset
        };

        var cloner = new CloneContext(registry) {
            ExternalIdRemap = id => map.TryGetValue(id, out var next) ? next : null
        };
        var cloned = cloner.Clone(elem);

        Assert.Equal(new FileReference.Managed(newFileAsset, ".png"), cloned.Source);
        Assert.Equal(newIconAsset, cloned.IconAsset);
    }

    [Fact]
    public void BrushModel_KindSwitch_RaisesIsGradient_AndUndoRedoRestoresKindAndStops() {
        var registry = TestRegistry.CreateCore();
        var bg = new BackgroundModifier();
        bg.BrushModel.Value = new SolidSpec(Colors.CornflowerBlue);

        var elem = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        elem.Modifiers.Add(bg);
        var doc = new SceneDocument(elem);

        var changedProps = new List<string?>();
        bg.BrushModel.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        var history = session.History;
        var editSession = new TestRegistry.TestEditSession(history, () => [elem]);

        // Solid -> Linear (raises IsGradient)
        using (editSession.BeginEdit("Switch to linear")) {
            bg.BrushModel.Value = new LinearSpec(
                [new ColorStop(0, Colors.Red), new ColorStop(1, Colors.Blue)],
                new Point(0, 0), new Point(1, 0));
        }
        Assert.True(bg.BrushModel.IsGradient);
        Assert.Contains(nameof(BrushModel.IsGradient), changedProps);

        changedProps.Clear();
        // Linear -> Radial (stays gradient, does NOT spuriously raise IsGradient)
        using (editSession.BeginEdit("Switch to radial")) {
            bg.BrushModel.Kind = BrushKind.Radial;
        }
        Assert.True(bg.BrushModel.IsGradient);
        Assert.DoesNotContain(nameof(BrushModel.IsGradient), changedProps);

        // Linear/Radial -> Solid (raises IsGradient)
        changedProps.Clear();
        using (editSession.BeginEdit("Switch back to solid")) {
            bg.BrushModel.Kind = BrushKind.Solid;
        }
        Assert.False(bg.BrushModel.IsGradient);
        Assert.Contains(nameof(BrushModel.IsGradient), changedProps);

        // Undo restores radial gradient + stops, then linear gradient, then original solid brush.
        Assert.True(history.CanUndo);
        history.Replay(redo: false);
        Assert.Equal(BrushKind.Radial, bg.BrushModel.Kind);
        Assert.True(bg.BrushModel.IsGradient);
        Assert.Equal(2, bg.BrushModel.Stops.Items.Count);

        history.Replay(redo: false);
        Assert.Equal(BrushKind.Linear, bg.BrushModel.Kind);
        Assert.True(bg.BrushModel.IsGradient);
        Assert.Equal(2, bg.BrushModel.Stops.Items.Count);

        history.Replay(redo: false);
        Assert.Equal(BrushKind.Solid, bg.BrushModel.Kind);
        Assert.False(bg.BrushModel.IsGradient);
        Assert.Equal(new SolidSpec(Colors.CornflowerBlue), bg.BrushModel.Value);

        // Redo back to radial gradient.
        history.Replay(redo: true);
        history.Replay(redo: true);
        Assert.Equal(BrushKind.Radial, bg.BrushModel.Kind);
        Assert.Equal(2, bg.BrushModel.Stops.Items.Count);
    }

    [Fact]
    public void MultiBinding_CancelEdit_RestoresMixedTargetsWithoutUndoEntry() {
        var registry = TestRegistry.CreateCore();
        var opacityField = TestRegistry.FindField<double>(registry, typeof(OpacityModifier), "opacity");

        var m1 = new OpacityModifier { Opacity = 0.8 };
        var m2 = new OpacityModifier { Opacity = 0.6 };
        var m3 = new OpacityModifier { Opacity = 0.9 };

        var e1 = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        var e2 = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        var e3 = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        e1.Modifiers.Add(m1);
        e2.Modifiers.Add(m2);
        e3.Modifiers.Add(m3);

        var doc = TestRegistry.CreateDocument(registry, root => {
            root.Children.Add(e1);
            root.Children.Add(e2);
            root.Children.Add(e3);
        });

        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        var history = session.History;
        var editSession = new TestRegistry.TestEditSession(history, () => [e1, e2, e3]);

        using var binding = new MultiBinding<double>([m1, m2, m3], opacityField, editSession);
        Assert.True(binding.IsMixed);

        int changed = 0;
        binding.Changed += () => changed++;

        binding.BeginEdit();
        binding.Set(0.25);
        binding.Set(0.4);
        Assert.False(binding.IsMixed);
        Assert.Equal(0.4, m1.Opacity);
        Assert.Equal(0.4, m2.Opacity);
        Assert.Equal(0.4, m3.Opacity);

        changed = 0;
        binding.CancelEdit();

        Assert.True(binding.IsMixed);
        Assert.Equal(0.8, m1.Opacity, precision: 6);
        Assert.Equal(0.6, m2.Opacity, precision: 6);
        Assert.Equal(0.9, m3.Opacity, precision: 6);
        Assert.Equal(1, changed);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void ModelBinding_CancelEdit_RestoresSingleTargetValue() {
        var registry = TestRegistry.CreateCore();
        var opacityField = TestRegistry.FindField<double>(registry, typeof(OpacityModifier), "opacity");
        var model = new OpacityModifier { Opacity = 0.7 };
        var elem = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        elem.Modifiers.Add(model);
        var doc = new SceneDocument(elem);

        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        var editSession = new TestRegistry.TestEditSession(session.History, () => [elem]);

        using var binding = new ModelBinding<double>(model, opacityField, editSession);
        binding.BeginEdit();
        binding.Set(0.2);
        Assert.Equal(0.2, model.Opacity);
        binding.CancelEdit();
        Assert.Equal(0.7, model.Opacity, precision: 6);
        Assert.False(session.History.CanUndo);
    }

    [Fact]
    public void OverrideBinding_CoalescesExternalNotificationsDuringWrite() {
        var field = new ModelField<double>("gain", "Gain", Properties.Number.WithRange(0, 10), 1.0);
        Action? notify = null;
        bool hasOverride = false;
        double current = 1.0;

        using var binding = new OverrideBinding<double>(
            field,
            defaultValue: 1.0,
            read: () => (hasOverride, current),
            write: v => {
                current = v;
                notify?.Invoke(); // Simulates EffectiveValue change
                hasOverride = true;
                notify?.Invoke(); // Simulates IsOverridden change
            },
            clear: () => {
                current = 1.0;
                notify?.Invoke();
                hasOverride = false;
                notify?.Invoke();
            },
            subscribe: h => notify += h,
            unsubscribe: h => notify -= h);

        int changed = 0;
        binding.Changed += () => changed++;

        binding.Set(3.0);
        Assert.Equal(1, changed);
        Assert.True(binding.IsOverridden);
        Assert.Equal(3.0, binding.Value);

        changed = 0;
        binding.Reset();
        Assert.Equal(1, changed);
        Assert.False(binding.IsOverridden);
        Assert.Equal(1.0, binding.Value);
    }

    [Fact]
    public void CoreProperties_TimeZone_ValidatesSystemTimeZoneIds() {
        Assert.True(CoreProperties.TimeZone.IsValid(TimeZoneInfo.Local.Id));
        Assert.True(CoreProperties.TimeZone.IsValid(TimeZoneInfo.Utc.Id));
        Assert.False(CoreProperties.TimeZone.IsValid(""));
        Assert.False(CoreProperties.TimeZone.IsValid("   "));
        Assert.False(CoreProperties.TimeZone.IsValid("Not/A_Real_Zone_12345"));
    }
}
