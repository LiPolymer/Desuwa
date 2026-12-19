using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desuwa.Framework.Assets;

public readonly record struct AssetId(Guid Value) {
    public override string ToString() => Value.ToString("D");
    public string ToString(string? format) => Value.ToString(format);

    // Plugin state uses the same discoverable tag for file and non-file assets.
    public JsonObject Write() => Value != Guid.Empty
        ? new JsonObject { ["$asset"] = ToString() }
        : throw new JsonException("Empty asset ID.");

    public static AssetId? Read(JsonNode? node) => node switch {
        null => null,
        JsonObject data when !data.ContainsKey("$file") => ReadId(data["$asset"]),
        _ => throw new JsonException("Invalid asset reference.")
    };

    internal static AssetId ReadId(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) &&
        Guid.TryParse(text, out var id) && id != Guid.Empty
            ? new AssetId(id) : throw new JsonException("Invalid asset ID.");
}
