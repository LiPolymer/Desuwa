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

public sealed record ModifierPrefabContent(IReadOnlyList<Modifier> Modifiers, IReadOnlyList<ParameterDefinition> Parameters);

public sealed record ModifierPrefabDocument(Guid Id, string Name, IReadOnlyList<Modifier> Modifiers,
    IReadOnlyList<ParameterDefinition> Parameters, string? Description = null, DateTimeOffset? UpdatedAt = null)
    : PrefabDocument(Id, Name, Description, UpdatedAt) {
    internal ConditionalWeakTable<object, JsonObject> Extensions { get; init; } = new();
    public override PrefabKind Kind => PrefabKind.Modifier;
    public override IReadOnlyList<ExposedParameter> ResolveParameters(PluginRegistry registry) =>
        ParameterCatalog.ResolveDefinitions(registry, Parameters, null, Modifiers);
}

/// <summary>Modifier definitions have no synthetic element. Members run at the link's position on the real host.</summary>
public static class ModifierPrefabs {
    public static IReadOnlyList<ParameterSource> Candidates(IReadOnlyList<Modifier> modifiers, PluginRegistry registry) =>
        ParameterCatalog.Collect(registry, [], null, modifiers);

    internal static void Validate(IReadOnlyList<Modifier> modifiers, PluginRegistry registry) {
        if (modifiers.Count == 0) throw new InvalidOperationException("请选择至少一个修饰器。");
        var singles = new HashSet<Type>();
        foreach (var modifier in modifiers) {
            if (modifier is PrefabModifier) throw new InvalidOperationException("请先解包嵌套的修饰器预置。");
            if (modifier is MissingModifier) throw new InvalidOperationException("请先安装缺失的修饰器插件。");
            if (registry[modifier].SingleModifier && !singles.Add(modifier.GetType()))
                throw new InvalidOperationException($"「{registry.ModifierName(modifier)}」仅允许一个实例。");
            ContentGraph.VisitReferences(modifier, registry, hit => {
                if (hit.Reference.Kind == ReferenceKind.Variable)
                    throw new InvalidOperationException("修饰器预置不能直接引用场景变量。请公开相应参数，在实例上绑定变量。");
            });
        }
    }

    public static ModifierPrefabDocument Extract(string name, IReadOnlyList<Modifier> modifiers,
        IReadOnlyList<ParameterDefinition> parameters, PluginRegistry registry) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var owner = modifiers.Count > 0 ? modifiers[0].Owner : null;
        var start = owner?.Modifiers.IndexOf(modifiers[0]) ?? 0;
        for (int i = 0; i < modifiers.Count; i++) {
            if (modifiers[i].Owner != owner || owner != null && (start + i >= owner.Modifiers.Count || owner.Modifiers[start + i] != modifiers[i]))
                throw new InvalidOperationException("请选择同一组件上连续的修饰器。");
        }
        // Snapshot before an async save. Keep member IDs stable because parameter paths refer to them.
        var codec = new PrefabSerializer(registry);
        var source = new ModifierPrefabDocument(Guid.NewGuid(), name.Trim(), modifiers, parameters);
        try {
            var copy = (ModifierPrefabDocument)codec.Deserialize(codec.Serialize(source));
            if (copy.ResolveParameters(registry).Count != parameters.Count)
                throw new InvalidOperationException("公开参数不属于所选修饰器。");
            return copy;
        } catch (JsonException ex) {
            throw new InvalidOperationException($"修饰器预置无效：{ex.Message}", ex);
        }
    }

    public static void ApplyDefaults(ModifierPrefabDocument document, PrefabModifier instance, PluginRegistry registry) {
        if (document.Id != instance.PrefabId) throw new InvalidOperationException("预置引用已更改。");
        Apply(document, instance, registry, strict: true, includeDrivers: false);
    }

    static void Apply(ModifierPrefabDocument document, PrefabModifier instance, PluginRegistry registry,
        bool strict, bool includeDrivers) {
        if (instance.Overrides.IsEmpty && (!includeDrivers || instance.Drivers.Count == 0)) return;
        var parameters = document.ResolveParameters(registry).ToDictionary(p => p.Id);
        const string stale = "实例有失效的参数覆盖或驱动，请先恢复或清理失效配置。";
        foreach (var (id, value) in instance.Overrides) {
            if (parameters.TryGetValue(id, out var parameter) && parameter.Accepts(value))
                parameter.Apply(value);
            else if (strict) throw new InvalidOperationException(stale);
        }
        if (!includeDrivers) return;
        foreach (var (slot, stack) in instance.Drivers) {
            if (!PrefabParameters.TryParseVariableId(slot, out var id) || !parameters.TryGetValue(id, out var parameter) || !parameter.Drivable) {
                if (strict) throw new InvalidOperationException(stale);
                continue;
            }
            var target = parameter.Source.Stack;
            target.Operations = DriverTree.Copy(stack.Operations, registry).AddRange(target.Operations);
        }
        // Composed trees can exceed the per-owner budget even if both inputs were individually valid.
        if (instance.Drivers.Count != 0) {
            var context = new DriverStateContext(registry);
            new SceneSerializer(registry).WriteModifiers(document.Modifiers, context, document.Extensions);
        }
    }

    internal static ModifierPrefabDocument Expand(PrefabModifier instance, PluginRegistry registry, IPrefabResolver? resolver, bool strict) {
        if (resolver?.Resolve(instance.PrefabId) is not ModifierPrefabDocument definition)
            throw new InvalidOperationException("找不到修饰器预置。");
        Validate(definition.Modifiers, registry);
        Apply(definition, instance, registry, strict, includeDrivers: strict);
        return definition;
    }

    public static IReadOnlyList<Modifier> Unpack(PrefabModifier instance, PluginRegistry registry, IPrefabResolver resolver) {
        try {
            var members = Expand(instance, registry, resolver, strict: true).Modifiers;
            var context = new CloneContext(registry);
            var result = new Modifier[members.Count];
            for (int i = 0; i < members.Count; i++) {
                result[i] = context.Clone(members[i]);
                result[i].IsEnabled &= instance.IsEnabled;
            }
            return result;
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
                Validate(stack.Modifiers, registry);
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
