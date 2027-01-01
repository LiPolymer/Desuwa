using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Prefabs;

public sealed partial class PrefabModifier : Modifier, IPrefabInstance {
    [ObservableProperty] public partial Guid PrefabId { get; set; }
    [ObservableProperty] public partial ImmutableDictionary<Guid, ParameterValue> Overrides { get; set; }
        = ImmutableDictionary<Guid, ParameterValue>.Empty;

    public override PresentationActivity Activity => PresentationActivity.Animated | PresentationActivity.Pointer;
}

public sealed record ModifierPrefabContent(IReadOnlyList<Modifier> Modifiers, IReadOnlyList<ParameterDefinition> Parameters) {
    public IReadOnlyList<SceneVariable> Variables { get; init; } = [];
}

public sealed record ModifierPrefabDocument(Guid Id, string Name, IReadOnlyList<Modifier> Modifiers,
    IReadOnlyList<ParameterDefinition> Parameters, string? Description = null, DateTimeOffset? UpdatedAt = null)
    : PrefabDocument(Id, Name, Description, UpdatedAt) {
    internal ConditionalWeakTable<object, JsonObject> Extensions { get; init; } = new();
    public IReadOnlyList<SceneVariable> Variables { get; init; } = [];
    public override PrefabKind Kind => PrefabKind.Modifier;
    public override IReadOnlyList<ExposedParameter> ResolveParameters(PluginRegistry registry) =>
        ParameterCatalog.ResolveDefinitions(registry, Parameters, Variables, null, Modifiers);
}

/// <summary>Modifier definitions have no synthetic element. Members run at the link's position on the real host.</summary>
public static class ModifierPrefabs {
    public static IReadOnlyList<ParameterSource> Candidates(IReadOnlyList<Modifier> modifiers, PluginRegistry registry,
        IReadOnlyList<SceneVariable>? variables = null) =>
        ParameterCatalog.Collect(registry, [], variables ?? [], null, modifiers);

    internal static void Validate(ModifierPrefabDocument document, PluginRegistry registry) {
        var modifiers = document.Modifiers;
        if (modifiers.Count == 0) throw new InvalidOperationException("请选择至少一个修饰器。");
        var singles = new HashSet<Type>();
        foreach (var modifier in modifiers) {
            if (modifier is PrefabModifier) throw new InvalidOperationException("请先解包嵌套的修饰器预置。");
            if (modifier is MissingModifier) throw new InvalidOperationException("请先安装缺失的修饰器插件。");
            if (registry[modifier].SingleModifier && !singles.Add(modifier.GetType()))
                throw new InvalidOperationException($"「{registry.ModifierName(modifier)}」仅允许一个实例。");
        }
        ValidateReferences(document, registry);
    }

    internal static void ValidateReferences(ModifierPrefabDocument document, PluginRegistry registry) {
        var locals = document.Variables.Select(v => v.Id).ToHashSet();
        foreach (var parameter in document.Parameters)
            if (parameter.Target.StartsWith("variable:", StringComparison.Ordinal) &&
                (!locals.Contains(parameter.Id) || parameter.Target != $"variable:{parameter.Id:D}"))
                throw new JsonException($"公开参数「{parameter.Name}」没有对应的局部变量。");
        void Check(ContentReferenceHit hit) {
            if (hit.Reference.Kind == ReferenceKind.Port)
                throw new JsonException("修饰器预置不能直接引用场景信号，请通过公开参数连接。");
            if (hit.Reference.Kind == ReferenceKind.Variable && hit.Reference.TargetId is { } id && !locals.Contains(id))
                throw new JsonException($"修饰器预置引用了不存在的局部变量「{id}」。");
        }
        foreach (var modifier in document.Modifiers) ContentGraph.VisitReferences(modifier, registry, Check);
        foreach (var variable in document.Variables) ContentGraph.VisitReferences(variable, registry, Check);
    }

    public static ModifierPrefabDocument Extract(string name, IReadOnlyList<Modifier> modifiers,
        IReadOnlyList<ParameterDefinition> parameters, PluginRegistry registry, SceneDocument? sourceDocument = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var owner = modifiers.Count > 0 ? modifiers[0].Owner : null;
        var start = owner?.Modifiers.IndexOf(modifiers[0]) ?? 0;
        for (int i = 0; i < modifiers.Count; i++) {
            if (modifiers[i].Owner != owner || owner != null && (start + i >= owner.Modifiers.Count || owner.Modifiers[start + i] != modifiers[i]))
                throw new InvalidOperationException("请选择同一组件上连续的修饰器。");
        }
        // Snapshot before an async save. Keep member IDs stable because parameter paths refer to them.
        var codec = new PrefabSerializer(registry);
        var variables = sourceDocument == null ? [] : ContentGraph.VariableClosure(modifiers, sourceDocument, registry);
        if (sourceDocument is { Parameters.Count: > 0 }) {
            var targets = ParameterCatalog.Collect(registry, sourceDocument.Parameters, variables, null, modifiers)
                .Select(p => p.Target).ToHashSet(StringComparer.Ordinal);
            foreach (var parameter in parameters) targets.Remove(parameter.Target);
            parameters = [.. parameters, .. sourceDocument.Parameters.Where(p => targets.Contains(p.Target))];
        }
        var source = new ModifierPrefabDocument(Guid.NewGuid(), name.Trim(), modifiers, parameters) {
            Variables = variables, Extensions = sourceDocument?.Extensions ?? new()
        };
        try {
            var copy = (ModifierPrefabDocument)codec.Deserialize(codec.Serialize(source));
            if (parameters.Count != 0) {
                var resolved = copy.ResolveParameters(registry).Select(p => p.Id).ToHashSet();
                if (parameters.Any(p => !resolved.Contains(p.Id)))
                    throw new InvalidOperationException("公开参数不属于所选修饰器或局部变量。");
            }
            return copy;
        } catch (JsonException ex) {
            throw new InvalidOperationException($"修饰器预置无效：{ex.Message}", ex);
        }
    }

    public static void ApplyDefaults(ModifierPrefabDocument document, PrefabModifier instance, PluginRegistry registry) {
        if (document.Id != instance.PrefabId) throw new InvalidOperationException("预置引用已更改。");
        Apply(document, instance, registry, strict: true);
    }

    static void Apply(ModifierPrefabDocument document, PrefabModifier instance, PluginRegistry registry,
        bool strict, HashSet<Guid>? externalRoots = null) {
        if (instance.Overrides.IsEmpty && (externalRoots == null || instance.Drivers.Count == 0)) return;
        var parameters = document.ResolveParameters(registry).ToDictionary(p => p.Id);
        const string stale = "实例有失效的参数覆盖或驱动，请先恢复或清理失效配置。";
        foreach (var (id, value) in instance.Overrides) {
            if (parameters.TryGetValue(id, out var parameter) && parameter.Accepts(value))
                parameter.Apply(value);
            else if (strict) throw new InvalidOperationException(stale);
        }
        if (externalRoots == null) return;
        foreach (var (slot, stack) in instance.Drivers) {
            if (!PrefabParameters.TryParseVariableId(slot, out var id) || !parameters.TryGetValue(id, out var parameter) || !parameter.Drivable) {
                if (strict) throw new InvalidOperationException(stale);
                continue;
            }
            var target = parameter.Source.Stack;
            var copied = DriverTree.Copy(stack.Operations, registry);
            foreach (var driver in copied) externalRoots.Add(driver.Id);
            target.Operations = copied.AddRange(target.Operations);
        }
    }

    internal static ModifierPrefabDocument Expand(PrefabModifier instance, PluginRegistry registry, IPrefabResolver? resolver, bool strict) =>
        Expand(instance, registry, resolver, strict, strict ? [] : null);

    static ModifierPrefabDocument Expand(PrefabModifier instance, PluginRegistry registry, IPrefabResolver? resolver,
        bool strict, HashSet<Guid>? externalRoots) {
        if (resolver?.Resolve(instance.PrefabId) is not ModifierPrefabDocument definition)
            throw new InvalidOperationException("找不到修饰器预置。");
        Validate(definition, registry);
        Apply(definition, instance, registry, strict, externalRoots);
        return definition;
    }

    public static (IReadOnlyList<Modifier> Modifiers, IReadOnlyList<SceneVariable> Variables) Unpack(
        PrefabModifier instance, PluginRegistry registry, IPrefabResolver resolver, SceneDocument targetDocument) {
        try {
            var externalRoots = new HashSet<Guid>();
            var definition = Expand(instance, registry, resolver, strict: true, externalRoots);
            var (members, variables) = new CloneContext(registry).CloneModifierContent(definition, externalRoots);
            foreach (var member in members) member.IsEnabled &= instance.IsEnabled;
            if (variables.Length > 0) {
                var usedNames = targetDocument.Variables.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var variable in variables)
                    variable.Name = PrefabSerializer.UniqueVariableName(definition.Name, variable.Name, usedNames);
            }
            // Validate the composed trees only after separating parent and local variable identities.
            if (externalRoots.Count != 0) {
                var context = new DriverStateContext(registry);
                new SceneSerializer(registry).WriteModifiers(members, context, null);
                DriverCodec.WriteVariables(new JsonObject(), variables, registry, context);
            }
            return (members, variables);
        } catch (JsonException ex) {
            throw new InvalidOperationException($"无法解包修饰器预置：{ex.Message}", ex);
        }
    }

    // Claim all required singletons together, never a partial prefix of an incompatible group.
    internal static string? Claim(Element host, IReadOnlyList<Modifier> members, PluginRegistry registry,
        HashSet<Type> occupied, bool adding) {
        foreach (var member in members) {
            if (!adding && !member.IsEnabled) continue;
            var entry = registry[member];
            if (PluginRegistry.HostIssue(host, entry) is { } issue) return issue;
            if (entry.SingleModifier && occupied.Contains(entry.ModelType))
                return $"「{registry.ModifierName(member)}」仅允许一个实例。";
        }
        if (!adding)
            foreach (var member in members)
                if (member.IsEnabled && registry[member].SingleModifier) occupied.Add(member.GetType());
        return null;
    }

    // A catalog pass reads each linked definition at most once and never constructs ordinary models.
    public static Func<ModifierRegistration, Guid?, string?> CheckAdditions(Element host, PluginRegistry registry, IPrefabResolver? resolver) {
        var occupied = new HashSet<Type>();
        var definitions = new Dictionary<Guid, ModifierPrefabDocument?>();
        ModifierPrefabDocument? Resolve(Guid id) {
            if (!definitions.TryGetValue(id, out var doc))
                definitions[id] = doc = resolver?.Resolve(id) as ModifierPrefabDocument;
            return doc;
        }
        foreach (var other in host.Modifiers) {
            if (other is PrefabModifier link) {
                if (Resolve(link.PrefabId) is { } stack)
                    foreach (var member in stack.Modifiers)
                        if (registry[member].SingleModifier) occupied.Add(member.GetType());
            } else if (registry[other].SingleModifier) {
                occupied.Add(other.GetType());
            }
        }
        return (entry, id) => {
            if (id == null) {
                if (PluginRegistry.HostIssue(host, entry) is { } issue) return issue;
                return entry.SingleModifier && occupied.Contains(entry.ModelType) ? "此修饰器仅允许一个实例。" : null;
            }
            if (Resolve(id.Value) is not { } stack) return "找不到修饰器预置。";
            try {
                Validate(stack, registry);
                return Claim(host, stack.Modifiers, registry, occupied, adding: true);
            } catch (Exception ex) when (ex is InvalidOperationException or JsonException) {
                return ex.Message;
            }
        };
    }

    public static string? Issue(Element host, Modifier candidate, PluginRegistry registry, IPrefabResolver? resolver, bool adding = false) {
        if (candidate is not PrefabModifier && !registry[candidate].SingleModifier)
            return PluginRegistry.HostIssue(host, registry[candidate]);
        if (adding)
            return CheckAdditions(host, registry, resolver)(registry[candidate], (candidate as PrefabModifier)?.PrefabId);
        var occupied = new HashSet<Type>();
        foreach (var other in host.Modifiers) {
            if (other == candidate) {
                if (other.IsEnabled) break;
                continue;
            }
            if (other.IsEnabled) Check(other);
        }
        return Check(candidate);

        string? Check(Modifier model) {
            try {
                if (model is PrefabModifier link)
                    return Claim(host, Expand(link, registry, resolver, strict: false).Modifiers, registry, occupied, adding: false);
                var entry = registry[model];
                if (PluginRegistry.HostIssue(host, entry) is { } issue) return issue;
                return entry.SingleModifier && !occupied.Add(entry.ModelType) ? "此修饰器仅允许一个实例。" : null;
            } catch (Exception ex) when (ex is InvalidOperationException or JsonException) {
                return ex.Message;
            }
        }
    }
}
