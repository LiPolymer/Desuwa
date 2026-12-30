using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed class PatchExecutor(SceneDocument scene, PluginRegistry registry) {
    internal const string Help = """
        Use GUIDs, root, or $aliases declared earlier in this batch. Operations:
        createElement(parent,type,name,as,fields), addModifier(target,type,as,fields), setField(target,field,value,expected?), replaceText(target,field,find,replace),
        setOwned(target,field,value), setPlacement(target,fields), setArrangement(target,type,as,fields), setEnabled(target,value), rename(target,name), move(target,index), remove(target),
        createVariable(name,kind,value,as), setVariable(target,value), setDriverStack(target,field,drivers),
        expose(target,field,name,group), unexpose(id), instantiatePrefab(target,id,as).
        fields and setField accept nested child objects, $type for polymorphic slots, and arrays to replace lists. Use paths like $bg/brush for fixed fields. setOwned takes native records. replaceText requires exactly one literal match. Driver items: {type,fields?,stacks?} or {variable:"$ref"}.
        For variable targets drive "value". Example [{"op":"createElement","parent":"root","type":"desuwa.core:clock","as":"$c","fields":{"format":"HH:mm"}}].
        """;

    internal Dictionary<string, Guid> Aliases { get; } = [];

    static string Key(JsonObject op, string key) => op[key]?.GetValue<string>() ?? throw new ArgumentException($"Missing {key}.");
    static JsonNode? Value(JsonObject op) => op.ContainsKey("value") ? op["value"] : throw new ArgumentException("Missing value.");

    static Guid? Id(ModelNode model) => model switch {
        Element e => e.Id, Modifier m => m.Id, Arrangement a => a.Id, OwnedModel o => o.Id,
        Driver d => d.Id, SceneVariable v => v.Id, _ => null
    };

    internal ModelNode Find(string path) {
        var parts = path.Split('/');
        var key = parts[0];
        var id = key == "root" ? scene.Root.Id : Aliases.TryGetValue(key, out var alias) ? alias : Guid.Parse(key);
        ModelNode? result = id == scene.Root.Id ? scene.Root : null;
        if (result == null)
            ContentGraph.Walk(scene, registry, n => { if (Id(n.Model) == id) result = n.Model; });
        if (result == null) throw new ArgumentException($"Unknown target {key}.");
        foreach (var child in parts.Skip(1))
            result = AuthoringPlugins.Child(registry[result.GetType()], result, child);
        return result;
    }

    static ModelField Field(ModelRegistration entry, string key) =>
        entry.GetFields().FirstOrDefault(f => f.Id == key && !f.Transient)
            ?? throw new ArgumentException($"Unknown field {entry.Id}.{key}. Check catalog_describe.");

    void Set(ModelRegistration entry, ModelNode model, string key, JsonNode? value, int depth = 0) {
        var child = entry.Children.FirstOrDefault(c => c.Key == key);
        if (child == null) {
            var field = Field(entry, key);
            if (!field.IsWritable) throw new ArgumentException($"Read-only field {entry.Id}.{key}.");
            field.DecodeValue(model, value?.DeepClone());
            return;
        }
        if (depth >= DriverStateContext.MaxOwnedDepth) throw new ArgumentException("Owned model nesting is too deep.");
        string path = $"{entry.Id}.{key}";
        OwnedModel ConfigureChild(JsonNode? input, OwnedModel? existing) {
            if (input is not JsonObject fields) throw new ArgumentException($"{path} requires an object.");
            var type = fields["$type"]?.GetValue<string>();
            OwnedRegistration? registration;
            if (type != null) registration = Catalog.Lookup(registry, type) as OwnedRegistration;
            else if (existing != null) registration = registry[existing.GetType()] as OwnedRegistration;
            else {
                var choices = AuthoringPlugins.ChildTypes(registry, child).Take(2).ToArray();
                if (choices.Length != 1) throw new ArgumentException($"Specify $type for {path}. See catalog_describe.");
                registration = choices[0];
            }
            if (registration == null || !child.ModelType.IsAssignableFrom(registration.ModelType) ||
                child.Kind == ChildKind.Fixed && registration.ModelType != existing?.GetType())
                throw new ArgumentException($"Invalid child type for {path}.");
            var target = existing?.GetType() == registration.ModelType ? existing : registration.Create();
            foreach (var (name, fieldValue) in fields)
                if (name != "$type") Set(registration, target, name, fieldValue, depth + 1);
            return target;
        }

        if (child.Kind == ChildKind.List) {
            if (value is not JsonArray array) throw new ArgumentException($"{path} requires an array.");
            child.Replace!(model, array.Select(item => ConfigureChild(item, null)));
        } else if (child.Kind == ChildKind.Slot && value == null) {
            child.Replace!(model, []);
        } else {
            var current = child.Get(model).SingleOrDefault();
            var next = ConfigureChild(value, current);
            if (next != current) child.Replace!(model, [next]);
        }
    }

    void Configure(ModelRegistration entry, ModelNode model, JsonObject op) {
        if (op["fields"] is not { } fields) return;
        foreach (var (key, value) in fields.AsObject()) Set(entry, model, key, value);
    }

    JsonNode? Encoded(ModelRegistration entry, ModelNode model, string key) {
        var child = entry.Children.FirstOrDefault(c => c.Key == key);
        return child != null ? child.Write(model, new DriverStateContext(registry)) : Field(entry, key).EncodeValue(model);
    }

    static void ReplaceText(ModelRegistration entry, ModelNode model, JsonObject op) {
        string key = Key(op, "field"), find = Key(op, "find"), replace = Key(op, "replace");
        var field = Field(entry, key);
        if (!field.IsWritable || field.Type.ValueType != typeof(string) || field.ReadObject(model) is not string text)
            throw new ArgumentException($"{entry.Id}.{key} must contain writable text.");
        if (find.Length == 0) throw new ArgumentException("find cannot be empty.");
        int start = text.IndexOf(find, StringComparison.Ordinal);
        if (start < 0) throw new ArgumentException($"No exact match in {entry.Id}.{key}.");
        if (text.IndexOf(find, start + 1, StringComparison.Ordinal) >= 0)
            throw new ArgumentException($"Ambiguous match in {entry.Id}.{key}. Include more surrounding text.");
        var next = string.Concat(text.AsSpan(0, start), replace, text.AsSpan(start + find.Length));
        field.DecodeValue(model, JsonValue.Create(next));
    }

    internal void ApplyBatch(JsonObject[] operations, PatchExecutor? baseline = null, int limit = 256) {
        if (operations.Length < 1 || operations.Length > limit) throw new ArgumentException($"Expected 1–{limit} operations.");
        // Compare against the common starting point, not our own earlier writes.
        if (baseline != null) RunOperations(operations, op => CheckConcurrent(op, baseline));
        RunOperations(operations, Apply);
    }

    static void RunOperations(JsonObject[] operations, Action<JsonObject> action) {
        for (int i = 0; i < operations.Length; i++) {
            try {
                action(operations[i]);
            } catch (Exception e) {
                throw new ArgumentException($"operations[{i}]: {e.Message}", e);
            }
        }
    }

    // Rebase only additive operations and independent field edits. Destructive
    // operations must be reconsidered against the latest document.
    void CheckConcurrent(JsonObject op, PatchExecutor baseline) {
        string action = Key(op, "op");
        if (action is "createElement" or "addModifier" or "instantiatePrefab" or "createVariable") return;
        if (op["target"]?.GetValue<string>() is not { } target)
            throw new InvalidOperationException("Stale revision. Inspect before retrying.");
        if (target.StartsWith('$')) return;
        var current = Find(target);
        var original = baseline.Find(target);
        if (current.GetType() != original.GetType() || Id(current) != Id(original))
            throw new InvalidOperationException("Target was replaced.");
        if (action == "rename") {
            static string Name(ModelNode node) => node switch {
                Element e => e.Name, SceneVariable v => v.Name, _ => throw new ArgumentException("Expected an element or variable.")
            };
            Expect(target, "name", Name(original), Name(current));
        } else if (action == "setEnabled") {
            static bool Enabled(ModelNode node) => node switch {
                Element e => e.IsEnabled, Modifier m => m.IsEnabled, _ => throw new ArgumentException("Expected an element or modifier.")
            };
            Expect(target, "isEnabled", Enabled(original), Enabled(current));
        } else if (action == "setVariable" && current is SceneVariable variable && original is SceneVariable oldVariable) {
            if (variable.Value != oldVariable.Value) throw new InvalidOperationException($"Conflict at {target}.value.");
        } else if (action is "setField" or "replaceText") {
            var entry = registry[current.GetType()];
            string key = Key(op, "field");
            Expect(target, key, Encoded(entry, original, key), Encoded(entry, current, key));
        } else if (action == "setPlacement" && current is Element child && original is Element old &&
                   child.Parent?.Arrangement is { } layout && old.Parent?.Arrangement is { } previous &&
                   layout.Id == previous.Id && registry[layout].Placement is { } placement) {
            foreach (var (key, _) in op["fields"]!.AsObject()) {
                var field = Field(placement, key);
                Expect(target, key, field.EncodeValue(placement.Resolve(previous, old)), field.EncodeValue(placement.Resolve(layout, child)));
            }
        } else throw new InvalidOperationException("Stale revision. Inspect before retrying this operation.");
    }

    static void Expect(string target, string field, JsonNode? expected, JsonNode? actual) {
        if (JsonNode.DeepEquals(expected, actual)) return;
        static string Summary(JsonNode? node) => node switch {
            JsonObject or JsonArray => "[nested value]",
            JsonValue value when value.TryGetValue<string>(out var text) && text.Length > 96 => $"[{text.Length} characters]",
            _ => node?.ToJsonString() ?? "null"
        };
        throw new InvalidOperationException($"Conflict at {target}.{field}: expected {Summary(expected)}, actual {Summary(actual)}.");
    }

    static void Append(IContainer parent, Element child) {
        int depth = 0;
        for (var ancestor = parent as Element; ancestor != null; ancestor = ancestor.Parent as Element)
            if (++depth > 125) throw new ArgumentException("Scene nesting exceeds the document limit.");
        parent.Children.Add(child);
    }

    void Apply(JsonObject op) {
        ModelNode Target() => Find(Key(op, "target"));
        ModelRegistration TypeEntry() => registry[Key(op, "type")];
        void Created(ModelNode model) {
            if (op["as"] is not { } key) return;
            var alias = key.GetValue<string>();
            if (!alias.StartsWith('$') || alias.Contains('/') || !Aliases.TryAdd(alias, Id(model)!.Value))
                throw new ArgumentException("Expected a unique $alias.");
        }
        switch (Key(op, "op")) {
            case "createElement": {
                var entry = (ElementRegistration)TypeEntry();
                var element = entry.Create();
                element.Name = op["name"]?.GetValue<string>() ?? entry.Catalog?.Name ?? entry.Id;
                Configure(entry, element, op);
                Append((IContainer)Find(Key(op, "parent")), element);
                Created(element);
                break;
            }
            case "addModifier": {
                var entry = (ModifierRegistration)TypeEntry();
                var modifier = entry.Create();
                Configure(entry, modifier, op);
                ((Element)Target()).Modifiers.Add(modifier);
                Created(modifier);
                break;
            }
            case "instantiatePrefab": {
                var id = Guid.Parse(Key(op, "id"));
                var info = registry.FindPrefab(id)?.Info ?? throw new ArgumentException("Unknown plugin prefab.");
                if (info.Kind == PrefabKind.Element) {
                    var element = new PrefabElement { PrefabId = id, Name = info.Name };
                    Append((IContainer)Target(), element);
                    Created(element);
                } else {
                    var modifier = new PrefabModifier { PrefabId = id };
                    ((Element)Target()).Modifiers.Add(modifier);
                    Created(modifier);
                }
                break;
            }
            case "replaceText": {
                var model = Target();
                ReplaceText(registry[model.GetType()], model, op);
                break;
            }
            case "setField": {
                var model = Target();
                var entry = registry[model.GetType()];
                var key = Key(op, "field");
                if (op.TryGetPropertyValue("expected", out var expected))
                    Expect(Key(op, "target"), key, expected, Encoded(entry, model, key));
                Set(entry, model, key, Value(op));
                break;
            }
            case "setOwned": {
                var model = Target();
                AuthoringPlugins.WriteChild(registry, registry[model.GetType()], model, Key(op, "field"), Value(op));
                break;
            }
            case "setPlacement": {
                if (op["fields"] is not JsonObject { Count: > 0 }) throw new ArgumentException("Expected placement fields.");
                var child = (Element)Target();
                var layout = child.Parent?.Arrangement ?? throw new ArgumentException("Root has no placement.");
                var entry = registry[layout].Placement ?? throw new ArgumentException("Layout has no placement.");
                Configure(entry, entry.Resolve(layout, child), op);
                break;
            }
            case "setArrangement": {
                var container = (IContainer)Target();
                var entry = (ArrangementRegistration)TypeEntry();
                registry.SelectArrangement(container, entry);
                Configure(entry, container.Arrangement, op);
                Created(container.Arrangement);
                break;
            }
            case "setEnabled": {
                bool enabled = Value(op)!.GetValue<bool>();
                switch (Target()) {
                    case Element e: e.IsEnabled = enabled; break;
                    case Modifier m: m.IsEnabled = enabled; break;
                    default: throw new ArgumentException("Expected an element or modifier.");
                }
                break;
            }
            case "rename": {
                string name = Key(op, "name");
                switch (Target()) {
                    case Element e: e.Name = name; break;
                    case SceneVariable variable: variable.Name = name; break;
                    default: throw new ArgumentException("Expected an element or variable.");
                }
                break;
            }
            case "move":
            case "remove": {
                int? index = Key(op, "op") == "move" ? op["index"]!.GetValue<int>() : null;
                switch (Target()) {
                    case Element { Parent: { } parent } e:
                        if (index is int i) parent.Children.Move(parent.Children.IndexOf(e), i);
                        else parent.Children.Remove(e);
                        break;
                    case Modifier { Owner: { } owner } m:
                        if (index is int j) owner.Modifiers.Move(owner.Modifiers.IndexOf(m), j);
                        else owner.Modifiers.Remove(m);
                        break;
                    case SceneVariable variable when index == null: scene.Variables.Remove(variable); break;
                    default: throw new ArgumentException("Expected a child element or modifier, or remove a variable.");
                }
                break;
            }
            case "createVariable": {
                var kind = DriverCodec.ParseValueKind(Key(op, "kind"));
                var variable = new SceneVariable { Name = Key(op, "name"), Kind = kind, Value = DriverCodec.DecodeValue(Value(op), kind) };
                scene.Variables.Add(variable);
                Created(variable);
                break;
            }
            case "setVariable": {
                var variable = (SceneVariable)Target();
                variable.Value = DriverCodec.DecodeValue(Value(op), variable.Kind);
                break;
            }
            case "setDriverStack": {
                var model = Target();
                string field = Key(op, "field");
                var slot = model is SceneVariable v ? v.CreateSlot() :
                    registry[model.GetType()].GetDriverSlots().SingleOrDefault(s => s.Id == field);
                if (slot == null || slot.Id != field) throw new ArgumentException($"Unknown driver slot {field}.");
                var stack = model is Driver d ? d.GetStack(field) : model.Drivers.For(field);
                stack.Operations = Stack(op["drivers"]!.AsArray(), slot.Kind, slot.Kind, slot);
                break;
            }
            case "expose": {
                var model = Target();
                var source = ParameterCatalog.Candidates(scene, registry).Single(p => p.Model == model &&
                    (model is SceneVariable || p.Field?.Id == Key(op, "field")));
                var id = model is SceneVariable v ? v.Id : Guid.NewGuid();
                if (model is SceneVariable exposed) exposed.IsExposed = true;
                scene.Parameters = scene.Parameters.Add(new(id, Key(op, "name"), op["group"]?.GetValue<string>() ?? "", source.Target));
                break;
            }
            case "unexpose": {
                var id = Guid.Parse(Key(op, "id"));
                var parameter = scene.Parameters.SingleOrDefault(p => p.Id == id);
                var variable = scene.Variables.SingleOrDefault(v => v.Id == id && v.IsExposed);
                if (parameter == null && variable == null) throw new ArgumentException("Unknown parameter.");
                if (variable != null) variable.IsExposed = false;
                if (parameter != null) scene.Parameters = scene.Parameters.Remove(parameter);
                break;
            }
            default: throw new ArgumentException("Unsupported operation.");
        }
    }

    ImmutableList<Driver> Stack(JsonArray items, DriverValueKind input, DriverValueKind output, DriverSlot slot) =>
        Stack(items, input, output, out _, slot);

    ImmutableList<Driver> Stack(JsonArray items, DriverValueKind input, DriverValueKind? output, out DriverValueKind resultKind,
        DriverSlot? slot = null, int depth = 1) {
        if (depth > DriverTree.MaxDepth) throw new ArgumentException("Driver nesting too deep.");
        var result = ImmutableList.CreateBuilder<Driver>();
        var kind = input;
        foreach (var item in items) {
            var spec = item!.AsObject();
            if (spec["variable"] is { } reference) {
                var variable = (SceneVariable)Find(reference.GetValue<string>());
                result.Add(new VariableDriver(variable.Id));
                kind = variable.Kind;
                continue;
            }
            var entry = registry.FindDriver(Key(spec, "type")) ?? throw new ArgumentException("Unknown driver.");
            var driver = entry.Create(slot);
            Configure(entry, driver, spec);
            var signature = entry.Signature(driver);
            if (entry.TransparentStack == null && !signature.Input.Accepts(kind))
                throw new ArgumentException($"{entry.Id} cannot consume {kind}.");
            var next = entry.TransparentStack == null ? signature.Output : kind;
            if (spec["stacks"] is JsonObject stacks) {
                foreach (var (key, steps) in stacks) {
                    var branch = entry.Stacks.FirstOrDefault(s => s.Id == key);
                    var field = entry.GetFields().FirstOrDefault(f => f.Id == key && f.Drivable);
                    var start = branch?.InputKind ?? field?.SignalKind ?? throw new ArgumentException($"Unknown stack {key}.");
                    bool transparent = entry.TransparentStack == key;
                    driver.GetStack(key).Operations = Stack(steps!.AsArray(), transparent ? kind : start,
                        transparent ? null : branch?.OutputKind ?? start, out var end, depth: depth + 1);
                    if (transparent) next = end;
                }
            }
            kind = next;
            result.Add(driver);
        }
        if (output != null && kind != output) throw new ArgumentException($"Stack produces {kind}, expected {output}.");
        resultKind = kind;
        return result.ToImmutable();
    }
}
