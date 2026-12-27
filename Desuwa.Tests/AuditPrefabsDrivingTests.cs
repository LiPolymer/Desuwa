using System.Text.Json.Nodes;
using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class AuditPrefabsDrivingTests {
    [Fact]
    public void ElementPrefab_UnpackInto_RemapsTemplateTextAndVariableDrivers() {
        var registry = TestRegistry.CreateCore();
        var parentVar = new SceneVariable {
            Name = "ParentText",
            Kind = DriverValueKind.String,
            Value = DriverValue.FromString("outside")
        };
        var localVar = new SceneVariable {
            Name = "LocalText",
            Kind = DriverValueKind.String,
            Value = DriverValue.FromString("inside"),
            IsExposed = true
        };
        var localToken = TemplateText.Token(localVar.Id);
        var parentToken = TemplateText.Token(parentVar.Id);

        var internalText = new TypographyElement { Text = $"{localToken}|{parentToken}" };
        var drivenText = new TypographyElement();
        drivenText.Drivers.For("text").Operations = [new VariableDriver(localVar.Id)];

        var prefabContent = TestRegistry.CreateDocument(registry, root => {
            root.Children.Add(internalText);
            root.Children.Add(drivenText);
        });
        prefabContent.Variables.Add(localVar);
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "Card", prefabContent);

        var target = TestRegistry.CreateDocument(registry);
        target.Variables.Add(parentVar);

        var (unpacked, addedVars) = new PrefabSerializer(registry).UnpackInto(
            prefab, new Dictionary<Guid, ParameterValue>(), target);

        var clonedVar = Assert.Single(addedVars);
        Assert.NotEqual(localVar.Id, clonedVar.Id);

        var container = Assert.IsType<Desuwa.CorePlugin.Elements.Container.ContainerElement>(unpacked);
        var unpackedTemplate = Assert.IsType<TypographyElement>(container.Children[0]);
        var unpackedDriven = Assert.IsType<TypographyElement>(container.Children[1]);

        Assert.Equal($"{TemplateText.Token(clonedVar.Id)}|{parentToken}", unpackedTemplate.Text);
        var varDriver = Assert.IsType<VariableDriver>(Assert.Single(unpackedDriven.Drivers.Get("text")));
        Assert.Equal(clonedVar.Id, varDriver.VariableId);

        // Original prefab stays untouched.
        Assert.Equal($"{localToken}|{parentToken}", internalText.Text);
    }

    [Fact]
    public void ElementPrefab_UnpackInto_PreservesExternalInstanceDriverRefOnGuidCollision() {
        var registry = TestRegistry.CreateCore();
        var sharedId = Guid.NewGuid();

        var localVar = new SceneVariable(sharedId) {
            Name = "Target",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(1),
            IsExposed = true
        };
        var drivenText = new TypographyElement { Text = TemplateText.Token(sharedId) };
        drivenText.Drivers.For("fontSize").Operations = [new VariableDriver(sharedId)];

        var prefabContent = TestRegistry.CreateDocument(registry, root => root.Children.Add(drivenText));
        prefabContent.Variables.Add(localVar);
        var prefab = new ElementPrefabDocument(Guid.NewGuid(), "Collision", prefabContent);

        var target = TestRegistry.CreateDocument(registry);
        target.Variables.Add(new SceneVariable(sharedId) {
            Name = "ParentVar",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(42)
        });

        var instanceDrivers = new DriverStackCollection();
        instanceDrivers.For(PrefabParameters.SlotIdFor(sharedId)).Operations = [new VariableDriver(sharedId)];

        var (unpacked, addedVars) = new PrefabSerializer(registry).UnpackInto(
            prefab, new Dictionary<Guid, ParameterValue>(), target, instanceDrivers);

        var clonedVar = Assert.Single(addedVars);
        Assert.NotEqual(sharedId, clonedVar.Id);

        // Migrated external driver on the cloned variable must still point to the parent's sharedId.
        var externalOp = Assert.IsType<VariableDriver>(Assert.Single(clonedVar.Drivers.Get(SceneVariable.ValueTarget)));
        Assert.Equal(sharedId, externalOp.VariableId);

        // Internal references on the element must point to the newly cloned local variable ID.
        var container = Assert.IsType<Desuwa.CorePlugin.Elements.Container.ContainerElement>(unpacked);
        var child = Assert.IsType<TypographyElement>(Assert.Single(container.Children));
        Assert.Equal(TemplateText.Token(clonedVar.Id), child.Text);
        var internalOp = Assert.IsType<VariableDriver>(Assert.Single(child.Drivers.Get("fontSize")));
        Assert.Equal(clonedVar.Id, internalOp.VariableId);
    }

    [Fact]
    public void ExposedParameter_UnresolvedResourceConstraint_ReportsUnavailableEditor() {
        var registry = TestRegistry.CreateCore();
        var variable = new SceneVariable {
            Name = "MissingRes",
            Kind = DriverValueKind.Resource,
            Value = DriverCodec.DecodeValue(
                new JsonObject { ["constraint"] = "missing.plugin:custom", ["file"] = null },
                DriverValueKind.Resource),
            IsExposed = true
        };
        var doc = TestRegistry.CreateDocument(registry);
        doc.Variables.Add(variable);

        var param = Assert.Single(ParameterCatalog.Resolve(doc, registry));
        Assert.False(param.Source.IsOwned);
        Assert.Null(param.PropertyType);

        var overrideEx = Assert.Throws<InvalidOperationException>(() => param.CreateOverrideBinding(
            read: () => (false, param.DefaultValue),
            write: _ => { },
            clear: () => { }));
        Assert.Contains("resource constraint", overrideEx.Message, StringComparison.OrdinalIgnoreCase);

        var previewEx = Assert.Throws<InvalidOperationException>(() => param.CreatePreviewBinding(param.DefaultValue));
        Assert.Contains("resource constraint", previewEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ExposedParameter_InvalidDisplayScale_FallsBackToOne(double badScale) {
        var registry = TestRegistry.CreateCore();
        var numberVar = new SceneVariable {
            Name = "Num",
            Kind = DriverValueKind.Number,
            Value = DriverValue.FromNumber(1),
            DisplayScale = badScale,
            IsExposed = true
        };
        var vecVar = new SceneVariable {
            Name = "Vec",
            Kind = DriverValueKind.Vector2,
            Value = DriverValue.FromVector(new(1, 2)),
            DisplayScale = badScale,
            IsExposed = true
        };
        var doc = TestRegistry.CreateDocument(registry);
        doc.Variables.Add(numberVar);
        doc.Variables.Add(vecVar);

        var parameters = ParameterCatalog.Resolve(doc, registry);
        Assert.Equal(2, parameters.Count);
        foreach (var param in parameters) {
            Assert.Equal(1d, param.Descriptor.DisplayScale);
            Assert.Equal(1d, param.PropertyType!.Hints.Number!.DisplayScale);
        }
    }
}
