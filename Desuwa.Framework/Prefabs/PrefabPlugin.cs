using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Prefabs;

/// <summary>
/// Built-in plugin registering the reference-based <see cref="PrefabElement"/>.
/// </summary>
public sealed class PrefabPlugin : IPlugin {
    public const string PluginId = "desuwa.prefabs";
    public const string ElementLocalId = "element";
    public const string ElementTypeId = $"{PluginId}:{ElementLocalId}";

    public string Id => PluginId;

    public void Register(PluginBuilder builder) {
        builder.Element<PrefabElement>(ElementLocalId)
            .State(WriteState, ReadState)
            .View(static (_, _) => new PrefabElementView())
            .Preview();
    }

    static void WriteState(PrefabElement element, JsonObject state) {
        state["prefabId"] = element.PrefabId == Guid.Empty ? null : element.PrefabId.ToString("D");
        if (element.Overrides.IsEmpty) {
            state.Remove("overrides");
            return;
        }
        var map = new JsonObject();
        foreach (var (id, value) in element.Overrides) {
            map[id.ToString("D")] = new JsonObject {
                ["kind"] = DriverCodec.GetKindName(value.Kind),
                ["value"] = DriverCodec.EncodeValue(value, value.Kind)
            };
        }
        state["overrides"] = map;
    }

    static void ReadState(PrefabElement element, JsonObject state) {
        element.PrefabId = state["prefabId"] is JsonValue idVal &&
                           idVal.TryGetValue<string>(out var idText) &&
                           Guid.TryParse(idText, out var parsed)
            ? parsed
            : Guid.Empty;

        if (state["overrides"] is not JsonObject map || map.Count == 0) {
            element.Overrides = ImmutableDictionary<Guid, DriverValue>.Empty;
            return;
        }

        var builder = ImmutableDictionary.CreateBuilder<Guid, DriverValue>();
        foreach (var (key, node) in map) {
            if (!Guid.TryParse(key, out var varId) || varId == Guid.Empty)
                continue;
            if (node is not JsonObject entry)
                continue;
            if (entry["kind"] is not JsonValue kindVal || !kindVal.TryGetValue<string>(out var kindName))
                continue;
            if (!entry.TryGetPropertyValue("value", out var valueNode))
                continue;
            try {
                var kind = DriverCodec.ParseValueKind(kindName);
                builder[varId] = DriverCodec.DecodeValue(valueNode, kind);
            } catch (JsonException) {
                // Skip invalid override entries gracefully.
            }
        }
        element.Overrides = builder.ToImmutable();
    }
}
