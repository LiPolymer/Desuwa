using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class RegistrySchemaSmokeTests {
    [Fact]
    public void AllRegisteredModels_HaveValidDefaultFields_AndJsonRoundtrip() {
        var registry = TestRegistry.CreateCore();
        var serializer = new SceneSerializer(registry);
        Assert.NotEmpty(registry.Registrations);

        var createMethod = typeof(PluginRegistry).GetMethod(nameof(PluginRegistry.Create))!;
        var failures = new List<string>();
        int checkedModels = 0;
        int checkedFields = 0;

        foreach (var reg in registry.Registrations) {
            if (reg.ModelType.Name.StartsWith("Missing", StringComparison.Ordinal))
                continue;

            IDrivable? instance = null;
            try {
                instance = reg switch {
                    DriverRegistration driverReg => driverReg.Create(),
                    OwnedRegistration => null,
                    PlacementRegistration => null,
                    ElementRegistration or ModifierRegistration or ArrangementRegistration
                        => (IDrivable)createMethod.MakeGenericMethod(reg.ModelType).Invoke(registry, null)!,
                    _ => null
                };
            } catch (Exception ex) {
                failures.Add($"[{reg.Id}] Create() failed: {ex.InnerException?.Message ?? ex.Message}");
                continue;
            }

            // Instantiate OwnedModels/Placements via parameterless ctor when available for live field checks.
            if (instance == null && reg.ModelType.GetConstructor(Type.EmptyTypes) != null) {
                try {
                    instance = (IDrivable)Activator.CreateInstance(reg.ModelType)!;
                } catch {
                    // Some owned models may require an owning parent; still validate their declared defaults below.
                }
            }

            checkedModels++;

            // 1. Validate every declared ModelField default value & PropertyType encode/decode roundtrip.
            foreach (var field in reg.GetFields()) {
                checkedFields++;
                try {
                    if (!field.AcceptsObject(field.DefaultObject))
                        failures.Add($"[{reg.Id}.{field.Id}] Default value '{field.DefaultObject}' is rejected by AcceptsObject.");

                    var encoded = field.Type.EncodeBoxed(field.DefaultObject);
                    var decoded = field.Type.DecodeBoxed(encoded);
                    if (!field.AcceptsObject(decoded))
                        failures.Add($"[{reg.Id}.{field.Id}] Decoded default '{decoded}' is rejected by AcceptsObject.");

                    if (instance != null && field.IsBound && !field.Transient) {
                        var liveValue = field.ReadObject(instance);
                        if (!field.AcceptsObject(liveValue))
                            failures.Add($"[{reg.Id}.{field.Id}] Initial live value '{liveValue}' is rejected by AcceptsObject.");

                        var liveEncoded = field.EncodeValue(instance);
                        var liveDecoded = field.Type.DecodeBoxed(liveEncoded);
                        if (!field.AcceptsObject(liveDecoded))
                            failures.Add($"[{reg.Id}.{field.Id}] Decoded live value '{liveDecoded}' is rejected by AcceptsObject.");
                    }
                } catch (Exception ex) {
                    failures.Add($"[{reg.Id}.{field.Id}] Field roundtrip failed: {ex.Message}");
                }
            }

            // 2. Full SceneSerializer roundtrip for Elements, Modifiers, and Arrangements.
            if (instance is Element element) {
                try {
                    // FolderViewElement requires an absolute folder path when serialized (assigned by its creator picker).
                    if (element is Desuwa.CorePlugin.Elements.Folder.FolderViewElement folder && string.IsNullOrEmpty(folder.Path))
                        folder.Path = Path.GetTempPath();
                    var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(element));
                    var bytes = serializer.Serialize(doc);
                    var restored = serializer.Deserialize(bytes);
                    Assert.Single(((IContainer)restored.Root).Children);
                } catch (Exception ex) {
                    failures.Add($"[{reg.Id}] Element SceneSerializer roundtrip failed: {ex.Message}");
                }
            } else if (instance is Modifier modifier) {
                try {
                    var doc = TestRegistry.CreateDocument(registry, root => ((Element)root).Modifiers.Add(modifier));
                    var bytes = serializer.Serialize(doc);
                    var restored = serializer.Deserialize(bytes);
                    Assert.Single(restored.Root.Modifiers);
                } catch (Exception ex) {
                    failures.Add($"[{reg.Id}] Modifier SceneSerializer roundtrip failed: {ex.Message}");
                }
            } else if (instance is Arrangement arrangement && reg is ArrangementRegistration arrReg) {
                try {
                    var doc = TestRegistry.CreateDocument(registry, root => {
                        registry.SelectArrangement(root, arrReg);
                        root.Children.Add(registry.Create<Desuwa.CorePlugin.Elements.Container.ContainerElement>());
                    });
                    var bytes = serializer.Serialize(doc);
                    var restored = serializer.Deserialize(bytes);
                    Assert.Equal(arrangement.GetType(), ((IContainer)restored.Root).Arrangement.GetType());
                } catch (Exception ex) {
                    failures.Add($"[{reg.Id}] Arrangement SceneSerializer roundtrip failed: {ex.Message}");
                }
            }
        }

        Assert.True(checkedModels > 10, $"Expected CorePlugin to register many models, got {checkedModels}.");
        Assert.True(checkedFields > 0, "Expected registered models to declare ModelFields.");
        Assert.True(failures.Count == 0,
            $"Schema smoke test failed ({failures.Count} issues across {checkedModels} models / {checkedFields} fields):\n"
            + string.Join("\n", failures));
    }
}
