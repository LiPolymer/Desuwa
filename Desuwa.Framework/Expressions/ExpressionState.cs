using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Properties;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Expressions;

/// <summary>Stable, typed AST codec. IDs are independent of names printed in the editor.</summary>
public static class ExpressionState {
    public static JsonObject Write(ExpressionNode expression) => expression switch {
        NumberLiteral n => new() { ["number"] = n.Value },
        TextLiteral s => new() { ["text"] = s.Value },
        CurveLiteral c => new() { ["curve"] = WriteCurve(c.Keys) },
        InputUse i => new() { ["input"] = i.Id, ["type"] = TypeName(i.Type) },
        VariableUse v => new() { ["variable"] = v.Id, ["type"] = TypeName(v.Type) },
        CallExpression c => new() { ["call"] = c.Id, ["type"] = TypeName(c.Type), ["args"] = WriteParts(c.Arguments) },
        TextTemplate t => new() { ["template"] = WriteParts(t.Parts) },
        _ => throw new JsonException("Unknown expression node.")
    };

    public static ExpressionNode Read(JsonNode? data) => ReadNode(Object(data));

    static ExpressionNode ReadNode(JsonObject data) {
        if (data.ContainsKey("number")) {
            var n = Take<double>(data, "number");
            return double.IsFinite(n) ? new NumberLiteral(n) : throw new JsonException("Non-finite expression literal.");
        }
        if (data.ContainsKey("text"))
            return new TextLiteral(Take<string>(data, "text"));
        if (data.ContainsKey("curve"))
            return new CurveLiteral(ReadCurve(ArrayField(data, "curve")));
        if (data.ContainsKey("input"))
            return new InputUse(Take<string>(data, "input"), ReadType(data));
        if (data.ContainsKey("variable"))
            return new VariableUse(Take<Guid>(data, "variable"), ReadType(data));
        if (data.ContainsKey("call"))
            return new CallExpression(Take<string>(data, "call"), ReadType(data), ReadParts(ArrayField(data, "args")));
        if (data.ContainsKey("template"))
            return new TextTemplate(ReadParts(ArrayField(data, "template")));
        throw new JsonException("Unknown expression record.");
    }

    static JsonArray WriteParts(ImmutableArray<ExpressionNode> parts) {
        var array = new JsonArray();
        foreach (var part in parts)
            array.Add(Write(part));
        return array;
    }

    static ImmutableArray<ExpressionNode> ReadParts(JsonArray array) =>
        array.Select(Read).ToImmutableArray();

    static JsonArray WriteCurve(ImmutableArray<DayKey> keys) {
        var array = new JsonArray();
        foreach (var key in keys)
            array.Add(WriteKey(key));
        return array;
    }

    internal static JsonObject WriteKey(DayKey key) {
        var data = new JsonObject { ["minute"] = key.Time.Minute, ["value"] = key.Value };
        if (key.Smooth)
            data["smooth"] = true;
        return data;
    }

    internal static DayKey ReadKey(JsonObject data, int previous) {
        int minute = Take<int>(data, "minute");
        var value = Take<double>(data, "value");
        if (minute <= previous || minute >= PropertyFrame.MinutesPerDay || !double.IsFinite(value))
            throw new JsonException("Invalid curve point: expected increasing minutes and finite values.");
        return new DayKey(new PropertyFrame(minute), value, data.ContainsKey("smooth") && Take<bool>(data, "smooth"));
    }

    static ImmutableArray<DayKey> ReadCurve(JsonArray array) {
        if (array.Count == 0)
            throw new JsonException("A curve needs at least one point.");
        var keys = ImmutableArray.CreateBuilder<DayKey>(array.Count);
        int previous = -1;
        foreach (var point in array) {
            var key = ReadKey(Object(point), previous);
            keys.Add(key);
            previous = key.Time.Minute;
        }
        return keys.MoveToImmutable();
    }

    static string TypeName(ExpressionType type) => type switch {
        ExpressionType.Number => "number",
        ExpressionType.Text => "text",
        ExpressionType.Curve => "curve",
        _ => throw new JsonException("Unknown expression type.")
    };

    static ExpressionType ReadType(JsonObject data) => Take<string>(data, "type") switch {
        "number" => ExpressionType.Number,
        "text" => ExpressionType.Text,
        "curve" => ExpressionType.Curve,
        _ => throw new JsonException("Unknown expression type.")
    };
}
