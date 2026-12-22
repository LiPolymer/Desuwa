using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Driving;

internal static class DriverCodec {
    internal static void WriteVariables(JsonObject root, VariableCollection variables, PluginRegistry registry) {
        DriverGraph.ValidateAcyclic(variables);
        if (variables.Count == 0) {
            root.Remove("variables");
            return;
        }
        var array = new JsonArray();
        foreach (var variable in variables) {
            var obj = new JsonObject {
                ["id"] = variable.Id,
                ["name"] = variable.Name,
                ["kind"] = KindName(variable.Kind),
                ["value"] = WriteValue(variable.Value, variable.Kind)
            };
            if (!string.IsNullOrEmpty(variable.Unit))
                obj["unit"] = variable.Unit;
            if (variable.Kind is DriverValueKind.Number or DriverValueKind.Vector2) {
                if (variable.DisplayScale != 1)
                    obj["displayScale"] = variable.DisplayScale;
                obj["min"] = variable.Min;
                obj["max"] = variable.Max;
                if (variable.Clamp)
                    obj["clamp"] = true;
            }
            WriteDrivers(obj, variable.Drivers, registry);
            ValidateVariable(variable, registry);
            array.Add(obj);
        }
        root["variables"] = array;
    }

    internal static void ReadVariables(JsonObject root, VariableCollection target, HashSet<Guid> ids, PluginRegistry registry) {
        if (!root.Remove("variables", out var node) || node == null)
            return;
        if (node is not JsonArray array)
            throw new JsonException("Expected 'variables' to be an array.");
        foreach (var item in array) {
            var obj = Object(item);
            var id = Take<Guid>(obj, "id");
            if (id == Guid.Empty || !ids.Add(id))
                throw new JsonException($"Invalid or duplicate variable ID '{id}'.");
            var name = Take<string>(obj, "name");
            var kind = ParseKind(Take<string>(obj, "kind"));
            if (!obj.Remove("value", out var valueNode))
                throw new JsonException($"Variable '{name}' is missing 'value'.");
            var value = ReadValue(valueNode, kind);
            var variable = new SceneVariable {
                Id = id,
                Name = name,
                Kind = kind,
                Value = value,
                Unit = obj.ContainsKey("unit") ? Take<string>(obj, "unit") : string.Empty,
                DisplayScale = obj.ContainsKey("displayScale") ? FiniteDouble(obj, "displayScale") : 1,
                Min = obj.ContainsKey("min") ? FiniteDouble(obj, "min") : -100,
                Max = obj.ContainsKey("max") ? FiniteDouble(obj, "max") : 100,
                Clamp = obj.ContainsKey("clamp") && Take<bool>(obj, "clamp"),
                Drivers = ReadDrivers(obj, registry, ids)
            };
            if (!DriverMath.IsFiniteInRange(variable.DisplayScale, 0.000001, 1_000_000))
                throw new JsonException($"Invalid display scale for '{name}'.");
            if (variable.Min > variable.Max)
                throw new JsonException($"Variable '{name}' has min > max.");
            ValidateVariable(variable, registry);
            target.Add(variable);
        }
        DriverGraph.ValidateAcyclic(target);
    }

    static void ValidateVariable(SceneVariable variable, PluginRegistry registry) {
        foreach (var driver in DriverTree.Walk(variable.Drivers)) {
            if (driver.Target != SceneVariable.ValueTarget)
                throw new JsonException($"Variable '{variable.Name}' has invalid driver target '{driver.Target}'.");
            if (registry.FindDriverSource(driver.SourceId)?.Scope == DriverSourceScope.Host)
                throw new JsonException($"Global variable '{variable.Name}' cannot bind host-scoped source '{driver.SourceId}'.");
        }
    }

    internal static void WriteDrivers(JsonObject record, ImmutableList<ValueDriver> drivers, PluginRegistry registry) {
        if (drivers.Count == 0) {
            record.Remove("drivers");
            return;
        }
        var ids = new HashSet<Guid>();
        JsonArray Encode(ImmutableList<ValueDriver> items, int depth, string? target) {
            var array = new JsonArray();
            foreach (var d in items) {
                Validate(d, ids, depth, target, registry);
                var obj = new JsonObject {
                    ["id"] = d.Id, ["operation"] = d.SourceId
                };
                if (target == null) obj["target"] = d.Target;
                if (!d.Enabled) obj["enabled"] = false;
                if (d.Name != null) obj["name"] = d.Name;
                if (d.VariableId is { } variable) obj["variableId"] = variable;
                if (d.Parameters.Count != 0) {
                    var args = new JsonObject();
                    foreach (var (key, value) in d.Parameters)
                        args[key] = new JsonObject { ["kind"] = KindName(value.Kind), ["value"] = WriteValue(value, value.Kind) };
                    obj["parameters"] = args;
                }
                if (d.Stacks.Count != 0) {
                    var stacks = new JsonObject();
                    foreach (var (key, children) in d.Stacks.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                        stacks[key] = Encode(children, depth + 1, d.Target);
                    obj["stacks"] = stacks;
                }
                array.Add(obj);
            }
            return array;
        }
        record["drivers"] = Encode(drivers, 1, null);
    }

    internal static ImmutableList<ValueDriver> ReadDrivers(JsonObject record, PluginRegistry registry, HashSet<Guid> documentIds, bool clone = false) {
        if (!record.Remove("drivers", out var node))
            return [];
        var driverIds = new HashSet<Guid>();
        ImmutableList<ValueDriver> Decode(JsonNode? data, int depth, string? parent) {
            if (data is not JsonArray array || depth > DriverTree.MaxDepth)
                throw new JsonException("Invalid driver stack or excessive depth.");
            var list = ImmutableList.CreateBuilder<ValueDriver>();
            foreach (var item in array) {
                var obj = Object(item);
                if (obj.ContainsKey("blend") || obj.ContainsKey("mix") || obj.ContainsKey("children") || obj.ContainsKey("amount") || obj.ContainsKey("color") || obj.ContainsKey("text"))
                    throw new JsonException("Legacy driver fields are not supported.");
                var id = Take<Guid>(obj, "id");
                if (id == Guid.Empty || !documentIds.Add(id))
                    throw new JsonException($"Duplicate or invalid operation ID '{id}'.");
                var target = parent ?? Take<string>(obj, "target");
                var operation = Take<string>(obj, "operation");
                var args = ImmutableDictionary.CreateBuilder<string, DriverValue>(StringComparer.Ordinal);
                if (obj.Remove("parameters", out var parameters)) {
                    foreach (var (key, arg) in Object(parameters)) {
                        var p = Object(arg);
                        var kind = ParseKind(Take<string>(p, "kind"));
                        if (!p.Remove("value", out var value))
                            throw new JsonException($"Missing parameter value '{key}'.");
                        args.Add(key, ReadValue(value, kind));
                    }
                }
                var stacks = ImmutableDictionary.CreateBuilder<string, ImmutableList<ValueDriver>>(StringComparer.Ordinal);
                if (obj.Remove("stacks", out var stackNode))
                    foreach (var (key, value) in Object(stackNode))
                        stacks.Add(key, Decode(value, depth + 1, target));
                var driver = new ValueDriver(target, operation) {
                    Id = clone ? Guid.NewGuid() : id,
                    Enabled = !obj.ContainsKey("enabled") || Take<bool>(obj, "enabled"),
                    Name = obj.ContainsKey("name") ? Take<string>(obj, "name") : null,
                    VariableId = obj.ContainsKey("variableId") ? Take<Guid>(obj, "variableId") : null,
                    Parameters = args.ToImmutable(),
                    Stacks = stacks.ToImmutable()
                };
                Validate(driver, driverIds, depth, parent, registry);
                list.Add(driver);
            }
            return list.ToImmutable();
        }
        return Decode(node, 1, null);
    }

    static double FiniteDouble(JsonObject obj, string key) {
        var value = Take<double>(obj, key);
        if (!double.IsFinite(value))
            throw new JsonException($"Expected finite number for '{key}'.");
        return value;
    }

    static void Validate(ValueDriver d, HashSet<Guid> ids, int depth, string? parent, PluginRegistry registry) {
        var descriptor = registry.FindDriverSource(d.SourceId);
        if (d.Id == Guid.Empty || !ids.Add(d.Id) || ids.Count > DriverTree.MaxNodes || depth > DriverTree.MaxDepth ||
            string.IsNullOrWhiteSpace(d.Target) || string.IsNullOrWhiteSpace(d.SourceId) || parent != null && d.Target != parent ||
            (d.SourceId == DriverSources.Variable) != d.VariableId.HasValue || d.VariableId == Guid.Empty)
            throw new JsonException($"Invalid operation '{d.SourceId}' on '{d.Target}'.");
        if (d.Stacks.Keys.Any(string.IsNullOrWhiteSpace) || d.Parameters.Keys.Any(string.IsNullOrWhiteSpace) ||
            d.SourceId == DriverSources.Variable && (d.Stacks.Count != 0 || d.Parameters.Count != 0))
            throw new JsonException($"Invalid operation payload '{d.SourceId}'.");
        if (descriptor != null) {
            foreach (var parameter in descriptor.Parameters)
                if (d.Parameters.TryGetValue(parameter.Id, out var value) && !parameter.Accepts(value))
                    throw new JsonException($"Invalid {d.SourceId} parameter '{parameter.Id}'.");
            foreach (var (slotId, children) in d.Stacks) {
                if (slotId.StartsWith('$') && descriptor.Parameters.Any(p => p.Drivable && p.StackId == slotId))
                    continue;
                var slot = descriptor.Stacks.FirstOrDefault(candidate => candidate.Id == slotId);
                if (slot == null)
                    throw new JsonException($"Unknown stack '{slotId}' for '{d.SourceId}'.");
                if (slot.MaxCount is { } max && children.Count > max)
                    throw new JsonException($"Stack '{slotId}' exceeds its maximum count.");
            }
        }
    }

    static string KindName(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => "number",
        DriverValueKind.Vector2 => "vector2",
        DriverValueKind.Bool => "bool",
        DriverValueKind.Color => "color",
        DriverValueKind.String => "string",
        _ => throw new JsonException($"Unknown variable kind '{kind}'.")
    };

    static DriverValueKind ParseKind(string name) => name switch {
        "number" => DriverValueKind.Number,
        "vector2" => DriverValueKind.Vector2,
        "bool" => DriverValueKind.Bool,
        "color" => DriverValueKind.Color,
        "string" => DriverValueKind.String,
        _ => throw new JsonException($"Invalid variable kind '{name}'.")
    };

    static JsonNode WriteValue(DriverValue value, DriverValueKind kind) => kind switch {
        DriverValueKind.Number => JsonValue.Create(value.AsNumber()),
        DriverValueKind.Vector2 => new JsonObject { ["x"] = value.AsVector().X, ["y"] = value.AsVector().Y },
        DriverValueKind.Bool => JsonValue.Create(value.AsBool()),
        DriverValueKind.Color => JsonValue.Create(DriverValue.FormatColor(value.AsColor())),
        DriverValueKind.String => JsonValue.Create(value.AsString()),
        _ => throw new JsonException($"Unknown value kind '{kind}'.")
    };

    static DriverValue ReadValue(JsonNode? node, DriverValueKind kind) {
        if (kind == DriverValueKind.Vector2) {
            var pair = Object(node);
            return DriverValue.FromVector(new(FiniteDouble(pair, "x"), FiniteDouble(pair, "y")));
        }
        if (node is not JsonValue value)
            throw new JsonException($"Expected scalar value for '{kind}'.");
        return kind switch {
            DriverValueKind.Number when value.TryGetValue<double>(out var d) && double.IsFinite(d) => DriverValue.FromNumber(d),
            DriverValueKind.Bool when value.TryGetValue<bool>(out var b) => DriverValue.FromBool(b),
            DriverValueKind.Color when value.TryGetValue<string>(out var c) => DriverValue.FromColor(ParseColor(c)),
            DriverValueKind.String when value.TryGetValue<string>(out var s) => DriverValue.FromString(s),
            _ => throw new JsonException($"Invalid value for '{kind}'.")
        };
    }

    static Color ParseColor(string text) =>
        Color.TryParse(text, out var color)
            ? color
            : throw new JsonException($"Invalid color '{text}'.");

}
