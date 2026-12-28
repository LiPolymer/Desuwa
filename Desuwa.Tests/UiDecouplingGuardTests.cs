using System.Reflection;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Logging;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class UiDecouplingGuardTests {
    static readonly Type ControlType = typeof(Control);

    static readonly Type[] GuardedTypes = [
        typeof(PropertyType<>),
        typeof(Properties),
        typeof(ModelField),
        typeof(ModelField<>),
        typeof(IPropertyBinding),
        typeof(IPropertyBinding<>),
        typeof(ModelBinding<>),
        typeof(MultiBinding<>),
        typeof(OverrideBinding<>),
        typeof(PreviewBinding<>),
        typeof(ModelRegistration),
        typeof(ExposedParameter),
        typeof(ParameterCatalog),
        typeof(ContentGraph),
        typeof(CloneContext),
        typeof(DriverValue),
        typeof(ParameterValue),
        typeof(ModelPropertyAttribute),
        typeof(PropertyKind),
        typeof(GeneratedModelSchemas),
        typeof(ModelAttribute),
        typeof(ElementAttribute),
        typeof(ArrangementAttribute),
        typeof(ModifierAttribute),
        typeof(DriverAttribute),
        typeof(OwnedAttribute),
        typeof(OwnedCollectionAttribute),
        typeof(PluginApiVersion),
        typeof(PluginManifest),
        typeof(PluginEnvironment),
        typeof(PluginLoadStatus),
        typeof(PluginLoadResult),
        typeof(PluginDiscovery),
        typeof(PluginCandidate),
        typeof(PluginOrigin),
        typeof(PagePlacement),
        typeof(LogLevel),
        typeof(LogEntry),
        typeof(IDesuwaLogger),
        typeof(IDesuwaLoggerFactory),
    ];

    [Fact]
    public void ContentModelTypes_DoNotReferenceAvaloniaControl() {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Instance | BindingFlags.Static |
                                   BindingFlags.DeclaredOnly;

        var violations = new List<string>();

        foreach (var type in GuardedTypes) {
            foreach (var field in type.GetFields(Flags)) {
                if (ReferencesControl(field.FieldType))
                    violations.Add($"{type.Name}.{field.Name} (field: {field.FieldType})");
            }

            foreach (var prop in type.GetProperties(Flags)) {
                if (ReferencesControl(prop.PropertyType))
                    violations.Add($"{type.Name}.{prop.Name} (property: {prop.PropertyType})");
                foreach (var idx in prop.GetIndexParameters()) {
                    if (ReferencesControl(idx.ParameterType))
                        violations.Add($"{type.Name}.{prop.Name}[{idx.Name}] (indexer param: {idx.ParameterType})");
                }
            }

            foreach (var method in type.GetMethods(Flags)) {
                if (ReferencesControl(method.ReturnType))
                    violations.Add($"{type.Name}.{method.Name} (return: {method.ReturnType})");
                foreach (var param in method.GetParameters()) {
                    if (ReferencesControl(param.ParameterType))
                        violations.Add($"{type.Name}.{method.Name}({param.Name}: {param.ParameterType})");
                }
                if (method.IsGenericMethodDefinition) {
                    foreach (var arg in method.GetGenericArguments()) {
                        foreach (var constraint in arg.GetGenericParameterConstraints()) {
                            if (ReferencesControl(constraint))
                                violations.Add($"{type.Name}.{method.Name}<{arg.Name}> (constraint: {constraint})");
                        }
                    }
                }
            }

            foreach (var ctor in type.GetConstructors(Flags)) {
                foreach (var param in ctor.GetParameters()) {
                    if (ReferencesControl(param.ParameterType))
                        violations.Add($"{type.Name}.ctor({param.Name}: {param.ParameterType})");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Content model types must not reference Avalonia.Controls.Control:\n" + string.Join("\n", violations));
    }

    static bool ReferencesControl(Type type, HashSet<Type>? visited = null) {
        visited ??= [];
        if (!visited.Add(type))
            return false;

        if (type == ControlType || (!type.IsGenericParameter && ControlType.IsAssignableFrom(type)))
            return true;

        if (type.HasElementType && type.GetElementType() is { } elem && ReferencesControl(elem, visited))
            return true;

        if (type.IsGenericType) {
            foreach (var arg in type.GetGenericArguments()) {
                if (ReferencesControl(arg, visited))
                    return true;
            }
        }

        return false;
    }
}
