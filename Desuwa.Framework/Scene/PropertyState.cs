using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Properties;

namespace Desuwa.Framework.Scene;

// Keep literals in the existing slots. Day tracks are optional, and unrelated state
// (including tracks on fields we don't know) remains in the document's extension data.
internal static class PropertyState {
    const string Day = PropertySet.DayTracks;

    internal static void Write(PropertySet properties, JsonObject state) {
        foreach (var field in properties.Fields) {
            switch (field) {
                case ToggleProperty toggle:
                    state[field.Key] = toggle.Value;
                    break;
                case NumberProperty number:
                    state[field.Key] = number.Literal;
                    if (number.IsBound) {
                        var tracks = SceneJson.Object(state[Day] ??= new JsonObject());
                        var keys = new JsonArray();
                        foreach (var key in number.Keys) {
                            var point = new JsonObject { ["minute"] = key.Time.Minute, ["value"] = key.Value };
                            if (key.Smooth)
                                point["smooth"] = true;
                            keys.Add(point);
                        }
                        tracks[field.Key] = keys;
                    }
                    break;
            }
        }
    }

    internal static void Read(PropertySet properties, JsonObject state) {
        var tracks = state.ContainsKey(Day) ? SceneJson.Object(state[Day]) : null;
        foreach (var field in properties.Fields) {
            switch (field) {
                case ToggleProperty toggle:
                    toggle.Value = SceneJson.Take<bool>(state, field.Key);
                    break;
                case NumberProperty number:
                    var literal = number.Checked(SceneJson.Take<double>(state, field.Key));
                    var keys = tracks != null && tracks.ContainsKey(field.Key)
                        ? ReadKeys(number, SceneJson.ArrayField(tracks, field.Key)) : [];
                    number.Replace(literal, keys);
                    break;
            }
        }
        if (tracks?.Count == 0)
            state.Remove(Day);
    }

    static ImmutableArray<DayKey> ReadKeys(NumberProperty number, JsonArray array) {
        var keys = ImmutableArray.CreateBuilder<DayKey>(array.Count);
        int previous = -1;
        foreach (var node in array) {
            var point = SceneJson.Object(node);
            int minute = SceneJson.Take<int>(point, "minute");
            if (minute <= previous)
                throw new JsonException($"Expected increasing times for '{number.Key}'.");
            var smooth = point.ContainsKey("smooth") && SceneJson.Take<bool>(point, "smooth");
            keys.Add(new DayKey(new PropertyFrame(minute), number.Checked(SceneJson.Take<double>(point, "value")), smooth));
            previous = minute;
        }
        return keys.MoveToImmutable();
    }
}
