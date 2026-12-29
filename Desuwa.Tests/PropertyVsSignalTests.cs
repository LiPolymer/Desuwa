using System.Reflection;
using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class PropertyVsSignalTests {
    enum BlendChoice { Normal, Screen }

    [Fact]
    public void DriverValue_HasNoSnapshotPollution() {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Instance | BindingFlags.Static;
        var type = typeof(DriverValue);

        Assert.Null(type.GetProperty("IsSnapshot", Flags));
        Assert.Null(type.GetMethod("Snapshot", Flags));
        Assert.Null(type.GetMethod("ReadSnapshot", Flags));
        Assert.DoesNotContain(type.GetMembers(Flags), m => m.Name.Contains("Snapshot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DrivableScalarField_CreatesDriverSlot_AndEvaluatesThroughDriverValues() {
        var registry = TestRegistry.CreateCore();
        var opacityField = TestRegistry.FindField<double>(registry, typeof(OpacityModifier), "opacity");
        Assert.True(opacityField.Drivable);
        Assert.True(opacityField.Type.SupportsSignal);
        Assert.NotNull(opacityField.Slot);
        Assert.Contains(registry[typeof(OpacityModifier)].GetDriverSlots(), s => s.Id == opacityField.Id);

        var variable = new SceneVariable {
            Name = "TargetOpacity",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(0.42),
            Min = 0,
            Max = 1,
            Clamp = true
        };
        var varId = variable.Id;

        var modifier = new OpacityModifier { Opacity = 0.9 };
        modifier.Drivers.For(opacityField.Id).Operations = [new VariableDriver(varId)];

        var element = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        element.Modifiers.Add(modifier);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(element));
        doc.Variables.Add(variable);

        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Runtime);
        using var surface = session.CreateSurface("headless");
        var values = new TestDriverValues(0.42);
        Assert.Equal(0.42, values.Get(opacityField, modifier.Opacity));

        // Also verify ParameterCatalog resolves drivable scalar field as a signal parameter.
        var candidate = ParameterCatalog.Candidates(doc, registry)
            .FirstOrDefault(c => c.Model == modifier && c.Field?.Id == opacityField.Id);
        Assert.NotNull(candidate);
        doc.Parameters = [new ParameterDefinition(Guid.NewGuid(), "Opacity", "", candidate!.Target)];
        var exposed = Assert.Single(ParameterCatalog.Resolve(doc, registry));
        Assert.True(exposed.Drivable);
        Assert.True(exposed.DefaultValue.TryGetSignal(out var signal));
        Assert.Equal(0.9, signal.AsNumber());
        Assert.NotNull(surface);
    }

    [Fact]
    public void NonSignalProperties_PersistViaParameterValueFromJson_WithoutEnteringDriverEngine() {
        var registry = TestRegistry.CreateCore();
        var imageSlot = TestRegistry.CreateImageSlot();
        var fileField = new ModelField<FileReference?>("img", "图片", Properties.File(imageSlot), null);
        var enumField = new ModelField<BlendChoice>("blend", "混合", Properties.Enum<BlendChoice>(
            (BlendChoice.Normal, "正常"), (BlendChoice.Screen, "滤色")), BlendChoice.Normal);

        Assert.False(fileField.Type.SupportsSignal);
        Assert.False(fileField.Drivable);
        Assert.False(enumField.Type.SupportsSignal);
        Assert.False(enumField.Drivable);

        // ParameterValue.FromJson wraps arbitrary property JSON without DriverValue snapshots.
        var managed = new FileReference.Managed(new AssetId(Guid.NewGuid()), ".png");
        var fileParam = ParameterValue.FromJson(fileField.TypedType.Encode(managed));
        Assert.True(fileParam.IsProperty);
        Assert.False(fileParam.TryGetSignal(out _));
        Assert.Equal(managed, fileField.TypedType.Decode(fileParam.ReadJson()));

        var enumParam = ParameterValue.FromJson(enumField.TypedType.Encode(BlendChoice.Screen));
        Assert.True(enumParam.IsProperty);
        Assert.False(enumParam.TryGetSignal(out _));
        Assert.Equal(BlendChoice.Screen, enumField.TypedType.Decode(enumParam.ReadJson()));

        // Composite OwnedModel (BrushModel) parameter stays non-drivable JSON property.
        var bg = new BackgroundModifier();
        var elem = registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>();
        elem.Modifiers.Add(bg);
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(elem));
        var brushCandidate = ParameterCatalog.Candidates(doc, registry)
            .FirstOrDefault(c => c.Model == bg.BrushModel && c.IsOwned);
        Assert.NotNull(brushCandidate);

        doc.Parameters = [new ParameterDefinition(Guid.NewGuid(), "BackgroundBrush", "", brushCandidate!.Target)];
        var exposed = Assert.Single(ParameterCatalog.Resolve(doc, registry));
        Assert.False(exposed.Drivable);
        Assert.True(exposed.DefaultValue.IsProperty);
        Assert.False(exposed.DefaultValue.TryGetSignal(out _));
        Assert.True(exposed.Accepts(exposed.DefaultValue));

        Assert.Contains(registry[typeof(MediaElement)].GetDriverSlots(), s => s.Id == "source" && s.Constraint == MediaFiles.Media);
        Assert.DoesNotContain(registry[typeof(BackgroundModifier)].GetDriverSlots(), s => s.Id == "brush");
    }

    sealed class TestDriverValues(double overrideOpacity) : IDriverValues {
        public bool HasDrivers => true;
        public bool Suspended { get; set; }
        public double GetNumber(string slotId, double baseValue) => slotId == "opacity" ? overrideOpacity : baseValue;
        public Avalonia.Vector GetVector(string slotId, Avalonia.Vector baseValue) => baseValue;
        public bool GetBool(string slotId, bool baseValue) => baseValue;
        public Avalonia.Media.Color GetColor(string slotId, Avalonia.Media.Color baseValue) => baseValue;
        public string GetString(string slotId, string baseValue) => baseValue;
        public DriverValue GetResource(string slotId, DriverValue basis) => basis;
    }
}
