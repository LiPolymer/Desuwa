using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Scene;

// Shared by the document reader and plugins migrating legacy records in place.
public static class SceneJson {
    public static JsonObject Object(JsonNode? data) => data as JsonObject ?? throw new JsonException("Expected an object.");

    public static JsonObject State(JsonObject record) {
        if (!record.TryGetPropertyValue("state", out var state))
            record["state"] = state = new JsonObject();
        return Object(state);
    }

    public static T Take<T>(JsonObject data, string key) =>
        data.Remove(key, out var value) && value is JsonValue scalar && scalar.TryGetValue<T>(out var result)
            ? result : throw new JsonException($"Missing or invalid '{key}'.");

    public static JsonArray ArrayField(JsonObject data, string key) =>
        data.Remove(key, out var value) && value is JsonArray array ? array : throw new JsonException($"Expected array '{key}'.");
}
