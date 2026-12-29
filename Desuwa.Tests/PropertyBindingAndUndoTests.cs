using System.Collections.Immutable;
using Avalonia.Media;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class PropertyBindingAndUndoTests {
    [Fact]
    public void ModelBinding_SupportsReadWriteResetCoercionAndEvents() {
        var loader = new PluginLoader();
        loader.Load(new TestRegistry.FakePlugin());
        var field = TestRegistry.FindField<double>(loader.Registry, typeof(TestRegistry.FakeModel), "opacity");
        var model = new TestRegistry.FakeModel { Opacity = 0.5 };

        int changed = 0;
        using var binding = new ModelBinding<double>(model, field);
        binding.Changed += () => changed++;

        Assert.Equal(0.5, binding.Value);
        Assert.Equal(1.0, binding.DefaultValue);
        Assert.False(binding.IsMixed);
        Assert.True(binding.IsOverridden);
        Assert.True(binding.IsVisible);

        // Coercion clamps out-of-range write to [0, 1].
        binding.Set(2.5);
        Assert.Equal(1.0, model.Opacity);
        Assert.Equal(1.0, binding.Value);
        Assert.False(binding.IsOverridden);
        Assert.True(changed > 0);

        // Reset restores default value.
        binding.Set(0.25);
        Assert.Equal(0.25, model.Opacity);
        binding.Reset();
        Assert.Equal(1.0, model.Opacity);
        Assert.False(binding.IsOverridden);
    }

    [Fact]
    public void MultiBinding_DetectsMixedValues_AndBatchesSliderDragIntoSingleUndoTransaction() {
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

        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        var history = session.History;
        var selection = new Element[] { e1, e2, e3 };
        var editSession = new TestRegistry.TestEditSession(history, () => selection);

        using var binding = new MultiBinding<double>([m1, m2, m3], opacityField, editSession);
        Assert.True(binding.IsMixed);

        // Single drag gesture: BeginEdit -> 10 intermediate Set calls ending at 0.75 -> EndEdit
        binding.BeginEdit();
        for (int i = 1; i <= 9; i++)
            binding.Set(0.1 * i);
        binding.Set(0.75);
        binding.EndEdit();

        Assert.False(binding.IsMixed);
        Assert.Equal(0.75, m1.Opacity);
        Assert.Equal(0.75, m2.Opacity);
        Assert.Equal(0.75, m3.Opacity);
        Assert.True(history.CanUndo);

        // One single undo restores all 3 elements back to 0.8, 0.6, 0.9 respectively.
        history.Replay(redo: false);
        Assert.Equal(0.8, m1.Opacity, precision: 6);
        Assert.Equal(0.6, m2.Opacity, precision: 6);
        Assert.Equal(0.9, m3.Opacity, precision: 6);
        Assert.False(history.CanUndo);
        Assert.True(binding.IsMixed);
    }

    [Fact]
    public void OverrideBinding_UpdatesOverridesWithoutMutatingTemplate_AndResetsCleanly() {
        var registry = TestRegistry.CreateCore();
        var variable = new SceneVariable {
            Name = "Speed",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(1.0),
            Min = 0,
            Max = 10,
            Clamp = true,
            IsExposed = true
        };
        var doc = TestRegistry.CreateDocument(registry);
        doc.Variables.Add(variable);
        doc.Parameters = [new ParameterDefinition(variable.Id, "Speed", "", $"variable:{variable.Id:D}")];
        var parameter = Assert.Single(ParameterCatalog.Resolve(doc, registry));

        // 1. VariableOverrides store
        var store = new VariableOverrides();
        using var varBinding = parameter.CreateOverrideBinding(
            read: () => (store.TryGet(parameter.Id, out var v), v),
            write: v => store.Set(parameter.Id, v),
            clear: () => store.Remove(parameter.Id));

        Assert.False(varBinding.IsOverridden);
        Assert.Equal(1.0, Assert.IsType<double>(varBinding.ValueObject));

        varBinding.SetObject(3.5);
        Assert.True(varBinding.IsOverridden);
        Assert.Equal(3.5, Assert.IsType<double>(varBinding.ValueObject));
        Assert.Equal(1.0, variable.Value.AsNumber()); // Template untouched!
        Assert.True(store.TryGetSignal(parameter.Id, out var storedSig));
        Assert.Equal(3.5, storedSig.AsNumber());

        // Setting back to default clears override
        varBinding.SetObject(1.0);
        Assert.False(varBinding.IsOverridden);
        Assert.Equal(0, store.Count);

        // 2. PrefabElement.Overrides store
        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        using var prefabBinding = parameter.CreateOverrideBinding(
            read: () => (prefab.Overrides.TryGetValue(parameter.Id, out var v), v),
            write: v => prefab.SetOverride(parameter.Id, v),
            clear: () => prefab.RemoveOverride(parameter.Id));

        prefabBinding.SetObject(4.25);
        Assert.True(prefabBinding.IsOverridden);
        Assert.True(prefab.Overrides.ContainsKey(parameter.Id));
        Assert.Equal(1.0, variable.Value.AsNumber()); // Template untouched!

        prefabBinding.Reset();
        Assert.False(prefabBinding.IsOverridden);
        Assert.False(prefab.Overrides.ContainsKey(parameter.Id));
    }

    [Fact]
    public void OwnedModelParameterOverride_RoundtripsBrushModelJsonWithoutMutatingTemplate() {
        var registry = TestRegistry.CreateCore();
        var bg = new BackgroundModifier();
        var templateBrush = new SolidSpec(Colors.CornflowerBlue);
        bg.BrushModel.Value = templateBrush;

        var elem = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        elem.Modifiers.Add(bg);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(elem));

        var candidate = ParameterCatalog.Candidates(doc, registry)
            .First(c => c.Model == bg.BrushModel && c.IsOwned);
        var paramId = Guid.NewGuid();
        doc.Parameters = [new ParameterDefinition(paramId, "Fill", "", candidate.Target)];
        var parameter = Assert.Single(ParameterCatalog.Resolve(doc, registry));

        var prefab = new PrefabElement { PrefabId = Guid.NewGuid() };
        var overrideDoc = new SceneSerializer(registry).Deserialize(new SceneSerializer(registry).Serialize(doc));
        var overrideBg = (BackgroundModifier)((Desuwa.Framework.Elements.IContainer)overrideDoc.Root).Children[0].Modifiers[0];
        overrideBg.BrushModel.Value = new SolidSpec(Colors.OrangeRed);
        var overrideExposed = Assert.Single(ParameterCatalog.Resolve(overrideDoc, registry));

        Assert.True(parameter.Accepts(overrideExposed.DefaultValue));
        Assert.True(overrideExposed.DefaultValue.IsProperty);

        prefab.SetOverride(paramId, overrideExposed.DefaultValue);
        Assert.True(prefab.Overrides.ContainsKey(paramId));
        Assert.Equal(templateBrush, bg.BrushModel.Value); // Template base untouched!

        // Apply into a fresh clone via SceneSession runtime presentation copy.
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Runtime);
        session.VariableOverrides.Set(paramId, overrideExposed.DefaultValue);
        Assert.Equal(templateBrush, bg.BrushModel.Value); // Original document untouched!

        prefab.RemoveOverride(paramId);
        Assert.False(prefab.Overrides.ContainsKey(paramId));
    }

    [Fact]
    public void PreviewBinding_KeepsEphemeralChangesAndDiscardsOnReset() {
        var field = new ModelField<double>("zoom", "缩放", Properties.Number.WithRange(0.5, 4.0), 1.0);
        double lastEmitted = -1;
        using var preview = new PreviewBinding<double>(field, 1.0, v => lastEmitted = v);

        Assert.False(preview.IsOverridden);
        preview.Set(2.5);
        Assert.True(preview.IsOverridden);
        Assert.Equal(2.5, preview.Value);
        Assert.Equal(2.5, lastEmitted);

        preview.Reset();
        Assert.False(preview.IsOverridden);
        Assert.Equal(1.0, preview.Value);
        Assert.Equal(1.0, lastEmitted);

        // Sync updates local value without firing write callback.
        lastEmitted = -1;
        preview.Sync(3.0);
        Assert.Equal(3.0, preview.Value);
        Assert.Equal(-1, lastEmitted);
    }
}
