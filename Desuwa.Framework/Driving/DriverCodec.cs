using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Driving;

public static class DriverCodec {
    internal static void WriteVariables(JsonObject root, IReadOnlyList<SceneVariable> variables, PluginRegistry registry, DriverStateContext context, bool bound = false) {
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
            if (variable.IsExposed)
                obj["exposed"] = true;
            context.BeginOwner(variable.Id);
            context.WriteDrivers(obj, variable);
            ValidateVariable(variable, registry, bound);
            array.Add(obj);
        }
        root["variables"] = array;
    }

    internal static void ReadVariables(JsonObject root, IList<SceneVariable> target, HashSet<Guid> ids, PluginRegistry registry,
        Dictionary<Guid, Guid>? idMap = null, bool bound = false) {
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
            if (value.Constraint is { } key && registry.FindConstraint(key.Id) is { } constraint)
                value = DriverValue.FromResource(constraint, value.AsResource());
            var variable = new SceneVariable(id) {
                Name = name,
                Kind = kind,
                Value = value,
                Unit = obj.ContainsKey("unit") ? Take<string>(obj, "unit") : string.Empty,
                DisplayScale = obj.ContainsKey("displayScale") ? FiniteDouble(obj, "displayScale") : 1,
                Min = obj.ContainsKey("min") ? FiniteDouble(obj, "min") : -100,
                Max = obj.ContainsKey("max") ? FiniteDouble(obj, "max") : 100,
                Clamp = obj.ContainsKey("clamp") && Take<bool>(obj, "clamp"),
                IsExposed = obj.ContainsKey("exposed") && Take<bool>(obj, "exposed")
            };
            if (idMap != null)
                idMap[id] = variable.Id = Guid.NewGuid();
            new DriverStateContext(registry, ids, idMap: idMap).ReadDrivers(obj, variable.Drivers);
            if (!DriverMath.IsFiniteInRange(variable.DisplayScale, 0.000001, 1_000_000))
                throw new JsonException($"Invalid display scale for '{name}'.");
            if (variable.Min > variable.Max)
                throw new JsonException($"Variable '{name}' has min > max.");
            ValidateVariable(variable, registry, bound);
            target.Add(variable);
        }
        DriverGraph.ValidateAcyclic(target);
    }

    static void ValidateVariable(SceneVariable variable, PluginRegistry registry, bool bound) {
        if (variable.Value.Constraint is { } type && !type.MayAccept(variable.Value.AsResource()))
            throw new JsonException($"Variable '{variable.Name}' expects {type.Id}.");
        foreach (var (key, _) in variable.Drivers)
            if (key != SceneVariable.ValueTarget)
                throw new JsonException($"Variable '{variable.Name}' has invalid driver target '{key}'.");
        foreach (var driver in DriverTree.Walk(variable.Drivers)) {
            if (!bound && registry.FindDriver(driver.SourceId)?.Scope == DriverSourceScope.Host)
                throw new JsonException($"Global variable '{variable.Name}' cannot bind host-scoped source '{driver.SourceId}'.");
        }
    }

    internal static void WriteDrivers(JsonObject record, DriverStackCollection drivers, PluginRegistry registry) =>
        new DriverStateContext(registry).WriteDrivers(record, drivers);

    internal static void ReadDrivers(JsonObject record, DriverStackCollection target, PluginRegistry registry,
        HashSet<Guid> documentIds, bool clone = false) =>
        new DriverStateContext(registry, documentIds, clone).ReadDrivers(record, target);

    internal static Driver Clone(Driver driver, PluginRegistry registry, Dictionary<Guid, Guid>? idMap = null) {
        var record = new DriverStateContext(registry).WriteOperation(driver);
        return new DriverStateContext(registry, clone: true, idMap: idMap).ReadOperation(record);
    }

    internal static double FiniteDouble(JsonObject obj, string key) {
        var value = Take<double>(obj, key);
        if (!double.IsFinite(value))
            throw new JsonException($"Expected finite number for '{key}'.");
        return value;
    }

    public static JsonObject EncodeOverride(ParameterValue value) => new() {
        ["kind"] = value.IsProperty ? "property" : KindName(value.Signal.Kind),
        ["value"] = value.IsProperty ? value.ReadJson() : WriteValue(value.Signal, value.Signal.Kind)
    };

    public static ParameterValue DecodeOverride(string name, JsonNode? node) =>
        name == "property"
            ? ParameterValue.FromJson(node)
            : ParameterValue.FromSignal(ReadValue(node, ParseKind(name)));

    public static string GetKindName(DriverValueKind kind) => KindName(kind);
    public static DriverValueKind ParseValueKind(string name) => ParseKind(name);
    public static JsonNode EncodeValue(DriverValue value, DriverValueKind kind) => WriteValue(value, kind);
    public static DriverValue DecodeValue(JsonNode? node, DriverValueKind kind) => ReadValue(node, kind);

    static string KindName(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => "number",
        DriverValueKind.Vector2 => "vector2",
        DriverValueKind.Bool => "bool",
        DriverValueKind.Color => "color",
        DriverValueKind.String => "string",
        DriverValueKind.Resource => "resource",
        _ => throw new JsonException($"Unknown variable kind '{kind}'.")
    };

    static DriverValueKind ParseKind(string name) => name switch {
        "number" => DriverValueKind.Number,
        "vector2" => DriverValueKind.Vector2,
        "bool" => DriverValueKind.Bool,
        "color" => DriverValueKind.Color,
        "string" => DriverValueKind.String,
        "resource" => DriverValueKind.Resource,
        _ => throw new JsonException($"Invalid variable kind '{name}'.")
    };

    internal static JsonNode WriteValue(DriverValue value, DriverValueKind kind) => kind switch {
        _ when value.Kind != kind => throw new JsonException($"Expected '{kind}', got '{value.Kind}'."),
        DriverValueKind.Number => JsonValue.Create(value.AsNumber()),
        DriverValueKind.Vector2 => new JsonObject { ["x"] = value.AsVector().X, ["y"] = value.AsVector().Y },
        DriverValueKind.Bool => JsonValue.Create(value.AsBool()),
        DriverValueKind.Color => JsonValue.Create(DriverValue.FormatColor(value.AsColor())),
        DriverValueKind.String => JsonValue.Create(value.AsString()),
        DriverValueKind.Resource => new JsonObject {
            ["constraint"] = value.Constraint?.Id ?? throw new JsonException("Missing resource constraint."),
            ["file"] = ResourceReference.EncodePersistent(value.AsResource(), value.Constraint)
        },
        _ => throw new JsonException($"Unknown value kind '{kind}'.")
    };

    internal static DriverValue ReadValue(JsonNode? node, DriverValueKind kind) {
        if (kind == DriverValueKind.Resource) {
            if (node is not JsonObject obj || obj["constraint"] is not JsonValue key || !key.TryGetValue<string>(out var id) ||
                string.IsNullOrWhiteSpace(id) || !obj.ContainsKey("file")) throw new JsonException("Invalid resource signal.");
            var type = ResourceConstraint.Unresolved(id);
            var reference = type.CollectionMember is { } member && obj["file"] is JsonObject collection && collection.ContainsKey("$collection")
                ? (ResourceReference)ResourceCollection.Decode(collection, member) : FileReference.Decode(obj["file"]);
            return DriverValue.FromResource(type, reference);
        }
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
