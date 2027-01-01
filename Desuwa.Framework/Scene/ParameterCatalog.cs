using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Scene;

public sealed record ParameterDefinition(Guid Id, string Name, string Group, string Target);

public sealed class ParameterSource {
    internal ParameterSource(string target, string label, string path, ModelNode model, Element? element,
        SceneVariable? variable, ModelField? field, OwnedRegistration? owned = null) {
        Target = target;
        Label = label;
        Path = path;
        Model = model;
        Element = element;
        Variable = variable;
        Field = field;
        Owned = owned;
    }

    public static ParameterSource ForVariable(SceneVariable variable) =>
        new($"variable:{variable.Id:D}", variable.Name, $"变量 › {variable.Name}", variable, null, variable, null);

    public string Target { get; }
    public string Label { get; }
    public string Path { get; }
    public ModelNode Model { get; }
    public Element? Element { get; }
    public SceneVariable? Variable { get; }
    public ModelField? Field { get; }
    internal OwnedRegistration? Owned { get; }
    public bool IsOwned => Owned != null;
    public bool Drivable => Model is SceneVariable || Field?.Drivable == true;
    internal string Slot => Field?.Id ?? SceneVariable.ValueTarget;
    internal DriverStack Stack => Model is Driver driver ? driver.GetStack(Slot) : Model.Drivers.For(Slot);
    internal ImmutableList<Driver> Operations => Model is Driver driver ? driver.Stack(Slot) : Model.Drivers.Get(Slot);

    public bool ConflictsWith(ParameterSource other) => Target == other.Target || Contains(other) || other.Contains(this);

    bool Contains(ParameterSource other) {
        if (!IsOwned) return false;
        for (ModelNode? node = other.Model; node != null; node = node.ParentNode)
            if (node == Model) return true;
        return false;
    }
}

public static class ParameterCatalog {
    public static IReadOnlyList<ParameterSource> Candidates(SceneDocument document, PluginRegistry registry) =>
        Collect(registry, document.Parameters, document.Variables, document.Root, []);

    internal static IReadOnlyList<ParameterSource> Collect(PluginRegistry registry,
        IReadOnlyList<ParameterDefinition> parameters, IReadOnlyList<SceneVariable> variables,
        Element? root, IReadOnlyList<Modifier> modifiers, IReadOnlyList<DetachedBlock>? detached = null) {
        var result = new List<ParameterSource>();
        var declared = parameters.Select(p => p.Target).ToHashSet(StringComparer.Ordinal);
        foreach (var v in variables) {
            result.Add(ParameterSource.ForVariable(v));
            Drivers(v, null, v, $"变量 › {v.Name}");
        }
        if (root != null) {
            VisitElement(root);
        } else {
            int index = 0;
            foreach (var modifier in modifiers)
                Visit(modifier, null, null, $"modifier:{modifier.Id:D}", $"{++index}. {registry.ModifierName(modifier)}");
        }
        if (detached != null) {
            foreach (var block in detached) {
                if (block.Model is Element element) VisitElement(element);
                else if (block.Model is Modifier modifier)
                    Visit(modifier, null, null, $"modifier:{modifier.Id:D}", registry.ModifierName(modifier));
            }
        }
        return result;

        void VisitElement(Element element) {
            var path = string.IsNullOrWhiteSpace(element.Name) ? element.GetType().Name : element.Name;
            Visit(element, element, null, $"element:{element.Id:D}", path);
            foreach (var modifier in element.Modifiers)
                Visit(modifier, element, null, $"modifier:{modifier.Id:D}", $"{path} › {registry.ModifierName(modifier)}");
            if (element is IContainer container)
                foreach (var child in container.Children) VisitElement(child);
        }

        void Drivers(ModelNode model, Element? element, SceneVariable? variable, string path) {
            int index = 0;
            foreach (var driver in DriverTree.Walk(model.Drivers)) {
                if (registry.FindDriver(driver.SourceId) is not { } entry) continue;
                Visit(driver, element, variable, $"driver:{driver.Id:D}", $"{path} › {++index}. {driver.Name ?? entry.Label}");
            }
        }

        void Visit(ModelNode model, Element? element, SceneVariable? variable, string key, string path) {
            var registration = registry[model.GetType()];
            if (registration is OwnedRegistration { IsEditable: true } owned)
                result.Add(new(key, owned.Label!, path, model, element, variable, null, owned));
            var fields = model is Driver driver ? driver.GetFields() : registration.GetFields();
            foreach (var field in fields) {
                var target = $"{key}/field:{field.Id}";
                if (!field.IsWritable || (!declared.Contains(target) &&
                    (!field.Exposable || field.Active?.Invoke(model) == false || field.Visible?.Invoke(model) == false))) continue;
                result.Add(new(target, field.Label, $"{path} › {field.Label}", model, element, variable, field));
            }
            if (model is not Driver) Drivers(model, element, variable, path);
            foreach (var relation in registration.Children) {
                int index = 0;
                foreach (var child in relation.Get(model)) {
                    var suffix = child.Id is { } id ? $":{id:D}" : "";
                    var label = (registry[child.GetType()] as OwnedRegistration)?.Label ?? relation.Key;
                    if (child.Id != null) label += $" {++index}";
                    Visit(child, element, variable, $"{key}/owned:{relation.Key}{suffix}", $"{path} › {label}");
                }
            }
        }
    }

    public static IReadOnlyList<ExposedParameter> Resolve(SceneDocument document, PluginRegistry registry) =>
        ResolveDefinitions(registry, document.Parameters, document.Variables, document.Root, []);

    internal static IReadOnlyList<ExposedParameter> ResolveDefinitions(PluginRegistry registry,
        IReadOnlyList<ParameterDefinition> parameters, IReadOnlyList<SceneVariable> variables,
        Element? root, IReadOnlyList<Modifier> modifiers, IReadOnlyList<DetachedBlock>? detached = null) {
        var result = new List<ExposedParameter>();
        if (parameters.Count > 0) {
            var sources = Collect(registry, parameters, variables, root, modifiers, detached).ToDictionary(s => s.Target, StringComparer.Ordinal);
            foreach (var definition in parameters) {
                if (!sources.TryGetValue(definition.Target, out var source) || source.Model is SceneVariable { IsExposed: false }) continue;
                if (result.Any(p => p.Source.ConflictsWith(source)))
                    throw new JsonException($"Conflicting parameter '{definition.Name}'.");
                result.Add(new(definition, source, registry));
            }
        }
        // Old scenes expose variables without a separate declaration. Keep their IDs and slots.
        foreach (var v in variables) {
            if (!v.IsExposed || result.Any(p => p.Id == v.Id)) continue;
            int split = v.Name.LastIndexOf('/');
            bool grouped = split > 0 && split < v.Name.Length - 1;
            var def = new ParameterDefinition(v.Id, grouped ? v.Name[(split + 1)..].Trim() : v.Name,
                grouped ? v.Name[..split].Trim() : "", $"variable:{v.Id:D}");
            result.Add(new(def, ParameterSource.ForVariable(v), registry));
        }
        return result;
    }

    public static int ApplyDefaults(SceneDocument document, PluginRegistry registry,
        IReadOnlyDictionary<Guid, ParameterValue> values, bool bake) {
        int count = 0;
        foreach (var parameter in Resolve(document, registry)) {
            if (!values.TryGetValue(parameter.Id, out var value) || !parameter.Accepts(value)) continue;
            if (bake) parameter.Apply(value);
            count++;
        }
        return count;
    }

    internal static void Write(IReadOnlyList<ParameterDefinition> parameters, JsonObject data) {
        if (parameters.Count == 0) return;
        var array = new JsonArray();
        foreach (var p in parameters)
            array.Add(new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["group"] = p.Group, ["target"] = p.Target });
        data["parameters"] = array;
    }

    internal static ImmutableList<ParameterDefinition> Read(JsonObject data, IReadOnlyList<SceneVariable> variables) {
        if (!data.Remove("parameters", out var node)) return [];
        if (node is not JsonArray array) throw new JsonException("Invalid parameter list.");
        var ids = new HashSet<Guid>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var parameters = ImmutableList.CreateBuilder<ParameterDefinition>();
        foreach (var item in array) {
            if (item is not JsonObject obj || obj["id"] is not JsonValue value || !value.TryGetValue<Guid>(out var id) ||
                id == Guid.Empty || !ids.Add(id)) throw new JsonException("Invalid or duplicate parameter identity.");
            string Text(string key) => obj[key] is JsonValue text && text.TryGetValue<string>(out var s) ? s : throw new JsonException($"Missing parameter {key}.");
            var name = Text("name");
            var target = Text("target");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target) || !targets.Add(target) ||
                (target.StartsWith("variable:", StringComparison.Ordinal) || variables.Any(v => v.Id == id)) &&
                target != $"variable:{id:D}")
                throw new JsonException("Invalid parameter target.");
            parameters.Add(new(id, name, Text("group"), target));
        }
        return parameters.ToImmutable();
    }
}
