using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Scene;

// Keep literals in the existing slots. Day tracks are optional, and unrelated state
// (including tracks on fields we don't know) remains in the document's extension data.
internal static class PropertyState {
    const string Day = PropertySet.DayTracks;
    const string Bindings = PropertySet.Expressions;

    internal static void Write(PropertySet properties, JsonObject state) {
        foreach (var field in properties.Fields) {
            switch (field) {
                case ToggleProperty toggle:
                    state[field.Key] = toggle.Value;
                    break;
                case NumberProperty number:
                    state[field.Key] = number.Literal;
                    if (number.Expression is { } expression) {
                        var bindings = SceneJson.Object(state[Bindings] ??= new JsonObject());
                        bindings[field.Key] = ExpressionState.Write(expression);
                    } else if (!number.Keys.IsEmpty) {
                        var tracks = SceneJson.Object(state[Day] ??= new JsonObject());
                        var keys = new JsonArray();
                        foreach (var key in number.Keys)
                            keys.Add(ExpressionState.WriteKey(key));
                        tracks[field.Key] = keys;
                    }
                    break;
            }
        }
    }

    internal static void Read(PropertySet properties, JsonObject state) {
        var tracks = state.ContainsKey(Day) ? SceneJson.Object(state[Day]) : null;
        var bindings = state.ContainsKey(Bindings) ? SceneJson.Object(state[Bindings]) : null;
        foreach (var field in properties.Fields) {
            switch (field) {
                case ToggleProperty toggle:
                    toggle.Value = SceneJson.Take<bool>(state, field.Key);
                    break;
                case NumberProperty number:
                    var literal = number.Checked(SceneJson.Take<double>(state, field.Key));
                    var keys = tracks != null && tracks.ContainsKey(field.Key)
                        ? ReadKeys(number, SceneJson.ArrayField(tracks, field.Key)) : [];
                    ExpressionNode? expression = bindings != null && bindings.Remove(field.Key, out var code)
                        ? ExpressionState.Read(code) : null;
                    if (expression != null && (expression.Type != ExpressionType.Number || !keys.IsEmpty))
                        throw new JsonException($"Invalid value source for '{field.Key}'.");
                    number.Replace(literal, keys, expression);
                    break;
            }
        }
        if (tracks?.Count == 0)
            state.Remove(Day);
        if (bindings?.Count == 0)
            state.Remove(Bindings);
    }

    static ImmutableArray<DayKey> ReadKeys(NumberProperty number, JsonArray array) {
        var keys = ImmutableArray.CreateBuilder<DayKey>(array.Count);
        int previous = -1;
        foreach (var node in array) {
            var key = ExpressionState.ReadKey(SceneJson.Object(node), previous);
            number.Checked(key.Value);
            keys.Add(key);
            previous = key.Time.Minute;
        }
        return keys.MoveToImmutable();
    }
}
