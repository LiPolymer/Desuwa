using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Driving;

internal static class DriverCodec {
    internal static void WriteVariables(JsonObject root, VariableCollection variables) {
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
            if (variable.Kind == DriverValueKind.Number) {
                if (variable.DisplayScale != 1)
                    obj["displayScale"] = variable.DisplayScale;
                obj["min"] = variable.Min;
                obj["max"] = variable.Max;
                if (variable.Clamp)
                    obj["clamp"] = true;
            }
            WriteDrivers(obj, variable.Drivers);
            array.Add(obj);
        }
        root["variables"] = array;
    }

    internal static void ReadVariables(JsonObject root, VariableCollection target, HashSet<Guid> ids) {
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
                Drivers = ReadDrivers(obj)
            };
            if (!DriverMath.IsFiniteInRange(variable.DisplayScale, 0.000001, 1_000_000))
                throw new JsonException($"Invalid display scale for '{name}'.");
            if (variable.Min > variable.Max)
                throw new JsonException($"Variable '{name}' has min > max.");
            foreach (var driver in variable.Drivers) {
                if (driver.Target != SceneVariable.ValueTarget)
                    throw new JsonException($"Variable '{name}' has invalid driver target '{driver.Target}'.");
                if (driver.SourceId == DriverSources.Hover)
                    throw new JsonException($"Global variable '{name}' cannot bind host-scoped source '{DriverSources.Hover}'.");
            }
            target.Add(variable);
        }
        DriverGraph.ValidateAcyclic(target);
    }

    internal static void WriteDrivers(JsonObject record, ImmutableList<ValueDriver> drivers) {
        if (drivers.Count == 0) {
            record.Remove("drivers");
            return;
        }
        var array = new JsonArray();
        foreach (var driver in drivers) {
            Validate(driver);
            var obj = new JsonObject {
                ["target"] = driver.Target,
                ["source"] = driver.SourceId,
                ["combine"] = CombineName(driver.Combine)
            };
            if (!driver.Enabled)
                obj["enabled"] = false;
            if (driver.Amount != 0)
                obj["amount"] = driver.Amount;
            if (driver.PeriodSeconds != 4)
                obj["period"] = driver.PeriodSeconds;
            if (driver.PhaseOffset != 0)
                obj["phase"] = driver.PhaseOffset;
            if (driver.Smoothing != 0.15)
                obj["smoothing"] = driver.Smoothing;
            if (driver.VariableId is { } varId)
                obj["variableId"] = varId;
            if (driver.ColorValue is { } color)
                obj["color"] = DriverValue.FormatColor(color);
            if (driver.TextValue != null)
                obj["text"] = driver.TextValue;
            array.Add(obj);
        }
        record["drivers"] = array;
    }

    internal static ImmutableList<ValueDriver> ReadDrivers(JsonObject record) {
        if (!record.Remove("drivers", out var node) || node == null)
            return [];
        if (node is not JsonArray array)
            throw new JsonException("Expected 'drivers' to be an array.");
        if (array.Count == 0)
            return [];
        var list = ImmutableList.CreateBuilder<ValueDriver>();
        foreach (var item in array) {
            var obj = Object(item);
            var target = Take<string>(obj, "target");
            var sourceId = Take<string>(obj, "source");
            var combine = obj.ContainsKey("combine") ? ParseCombine(Take<string>(obj, "combine")) : DriverCombine.Add;
            var amount = obj.ContainsKey("amount") ? FiniteDouble(obj, "amount") : 0;
            var period = obj.ContainsKey("period") ? FiniteDouble(obj, "period") : 4;
            var phase = obj.ContainsKey("phase") ? FiniteDouble(obj, "phase") : 0;
            var smoothing = obj.ContainsKey("smoothing") ? FiniteDouble(obj, "smoothing") : 0.15;
            Guid? variableId = obj.ContainsKey("variableId") ? Take<Guid>(obj, "variableId") : null;
            Color? color = obj.ContainsKey("color") ? ParseColor(Take<string>(obj, "color")) : null;
            string? text = obj.ContainsKey("text") ? Take<string>(obj, "text") : null;
            var driver = new ValueDriver(target, sourceId, combine, amount, period, phase, smoothing, variableId, color, text) {
                Enabled = !obj.ContainsKey("enabled") || Take<bool>(obj, "enabled")
            };
            Validate(driver);
            list.Add(driver);
        }
        return list.ToImmutable();
    }

    static double FiniteDouble(JsonObject obj, string key) {
        var value = Take<double>(obj, key);
        if (!double.IsFinite(value))
            throw new JsonException($"Expected finite number for '{key}'.");
        return value;
    }

    static void Validate(ValueDriver driver) {
        if (string.IsNullOrWhiteSpace(driver.Target))
            throw new JsonException("Driver target cannot be empty.");
        if (string.IsNullOrWhiteSpace(driver.SourceId))
            throw new JsonException("Driver source cannot be empty.");
        if (!DriverMath.IsFiniteInRange(driver.Amount, -DriverMath.MaxAmount, DriverMath.MaxAmount))
            throw new JsonException($"Driver amount must be within ±{DriverMath.MaxAmount}.");
        if (!DriverMath.IsFiniteInRange(driver.PeriodSeconds, DriverMath.MinPeriod, DriverMath.MaxPeriod))
            throw new JsonException($"Driver period must be between {DriverMath.MinPeriod} and {DriverMath.MaxPeriod}.");
        if (!DriverMath.IsFiniteInRange(driver.PhaseOffset, 0, DriverMath.MaxPhase))
            throw new JsonException($"Driver phase must be between 0 and {DriverMath.MaxPhase}.");
        if (!DriverMath.IsFiniteInRange(driver.Smoothing, 0, DriverMath.MaxSmoothing))
            throw new JsonException($"Driver smoothing must be between 0 and {DriverMath.MaxSmoothing}.");
        if (driver.SourceId == DriverSources.Variable && (driver.VariableId == null || driver.VariableId == Guid.Empty))
            throw new JsonException("Variable driver requires a valid 'variableId'.");
    }

    static string KindName(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => "number",
        DriverValueKind.Bool => "bool",
        DriverValueKind.Color => "color",
        DriverValueKind.String => "string",
        _ => throw new JsonException($"Unknown variable kind '{kind}'.")
    };

    static DriverValueKind ParseKind(string name) => name switch {
        "number" => DriverValueKind.Number,
        "bool" => DriverValueKind.Bool,
        "color" => DriverValueKind.Color,
        "string" => DriverValueKind.String,
        _ => throw new JsonException($"Invalid variable kind '{name}'.")
    };

    static JsonNode WriteValue(DriverValue value, DriverValueKind kind) => kind switch {
        DriverValueKind.Number => JsonValue.Create(value.AsNumber()),
        DriverValueKind.Bool => JsonValue.Create(value.AsBool()),
        DriverValueKind.Color => JsonValue.Create(DriverValue.FormatColor(value.AsColor())),
        DriverValueKind.String => JsonValue.Create(value.AsString()),
        _ => throw new JsonException($"Unknown value kind '{kind}'.")
    };

    static DriverValue ReadValue(JsonNode? node, DriverValueKind kind) {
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

    static string CombineName(DriverCombine combine) => combine switch {
        DriverCombine.Add => "add",
        DriverCombine.Multiply => "multiply",
        DriverCombine.Override => "override",
        DriverCombine.Threshold => "threshold",
        DriverCombine.Invert => "invert",
        DriverCombine.Lerp => "lerp",
        DriverCombine.Select => "select",
        _ => throw new JsonException($"Unknown driver combine '{combine}'.")
    };

    static DriverCombine ParseCombine(string name) => name switch {
        "add" => DriverCombine.Add,
        "multiply" => DriverCombine.Multiply,
        "override" => DriverCombine.Override,
        "threshold" => DriverCombine.Threshold,
        "invert" => DriverCombine.Invert,
        "lerp" => DriverCombine.Lerp,
        "select" => DriverCombine.Select,
        _ => throw new JsonException($"Invalid driver combine '{name}'.")
    };
}
