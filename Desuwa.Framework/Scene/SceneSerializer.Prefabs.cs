using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Scene;

public sealed partial class SceneSerializer {
    /// <summary>
    /// Replaces <paramref name="original"/> with <paramref name="replacement"/> inside <paramref name="parent"/>,
    /// preserving list order and all remembered layout placements (active and inactive).
    /// </summary>
    public static void ReplaceElement(IContainer parent, Element original, Element replacement) {
        var children = parent.Children;
        int index = children.IndexOf(original);
        if (index < 0)
            return;

        var transfers = new List<(Arrangement Layout, Placement Placement)>();
        foreach (var (layout, map) in children.Placements) {
            if (map.TryGetValue(original.Id, out var placement))
                transfers.Add((layout, placement));
        }

        children.RemoveAt(index);
        foreach (var (layout, placement) in transfers)
            children.Remember(layout)[replacement.Id] = placement;
        children.Insert(index, replacement);
    }

    internal JsonObject WriteElementSnapshot(SceneDocument? document, Element element) {
        var context = new DriverStateContext(registry);
        return WriteElement(document, element, 0, context);
    }

    internal byte[] SerializeElementSubtree(SceneDocument document, Element element, out HashSet<Guid> referencedVariableIds) {
        var context = new DriverStateContext(registry);
        var node = WriteElement(document, element, 0, context);
        referencedVariableIds = ContentGraph.CollectVariableIds(element, registry);
        return JsonSerializer.SerializeToUtf8Bytes(node);
    }

    internal Element CloneElementInto(SceneDocument? targetDocument, JsonObject elementNode, Dictionary<Guid, Guid>? idMap = null) {
        var reader = new Reader(registry, cloneInto: targetDocument, idMap: idMap, clone: true);
        return reader.ReadElement(elementNode);
    }

    static void CollectReferencedVariableIds(JsonNode? node, HashSet<Guid> target) {
        if (node == null)
            return;
        if (node is JsonArray array) {
            foreach (var item in array)
                CollectReferencedVariableIds(item, target);
            return;
        }
        if (node is not JsonObject obj)
            return;
        if (obj["operation"] is JsonValue op && op.TryGetValue<string>(out var opId) &&
            opId == DriverSources.Variable &&
            obj["variableId"] is JsonValue idVal && idVal.TryGetValue<string>(out var idText) &&
            Guid.TryParse(idText, out var id) && id != Guid.Empty) {
            target.Add(id);
        }
        foreach (var pair in obj)
            CollectReferencedVariableIds(pair.Value, target);
    }
}
