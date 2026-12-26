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
    public const string ModifierTypeId = $"{PluginId}:modifier";

    public string Id => PluginId;

    public void Register(PluginBuilder builder) {
        builder.Modifier<PrefabModifier>("modifier")
            .State(PrefabInstanceState.Write, PrefabInstanceState.Read);
        builder.Element<PrefabElement>(ElementLocalId)
            .State(PrefabInstanceState.Write, PrefabInstanceState.Read)
            .View(static (_, _) => new PrefabElementView())
            .Preview();
    }
}

internal static class PrefabInstanceState {
    internal static void Write(IPrefabInstance element, JsonObject state) {
        state["prefabId"] = element.PrefabId == Guid.Empty ? null : element.PrefabId.ToString("D");
        if (element.Overrides.IsEmpty) {
            state.Remove("overrides");
            return;
        }
        var map = new JsonObject();
        foreach (var (id, value) in element.Overrides) {
            map[id.ToString("D")] = DriverCodec.EncodeOverride(value);
        }
        state["overrides"] = map;
    }

    internal static void Read(IPrefabInstance element, JsonObject state) {
        element.PrefabId = state["prefabId"] is JsonValue idVal &&
                           idVal.TryGetValue<string>(out var idText) &&
                           Guid.TryParse(idText, out var parsed)
            ? parsed
            : Guid.Empty;

        if (state["overrides"] is not JsonObject map || map.Count == 0) {
            element.Overrides = ImmutableDictionary<Guid, ParameterValue>.Empty;
            return;
        }

        var builder = ImmutableDictionary.CreateBuilder<Guid, ParameterValue>();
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
                builder[varId] = DriverCodec.DecodeOverride(kindName, valueNode);
            } catch (JsonException) {
                // Skip invalid override entries gracefully.
            }
        }
        element.Overrides = builder.ToImmutable();
    }
}
