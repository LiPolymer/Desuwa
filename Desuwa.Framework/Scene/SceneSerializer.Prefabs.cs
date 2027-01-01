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

    /// <summary>Serializes one element subtree using the document's normal persistence format.</summary>
    public string SerializeElement(SceneDocument document, Element element) =>
        WriteElementSnapshot(document, element).ToJsonString(Options);

    internal JsonObject WriteElementSnapshot(SceneDocument? document, Element element) {
        var context = new DriverStateContext(registry);
        return WriteElement(document, element, 0, context);
    }

    internal BlockBoard CloneBoardInto(SceneDocument source, BlockBoard board, SceneDocument target, Dictionary<Guid, Guid> idMap) {
        if (board.IsEmpty) return board;
        var snapshot = WriteBoard(source, new DriverStateContext(registry), board);
        return new Reader(registry, cloneInto: target, idMap: idMap).ReadBoard(snapshot);
    }

    internal Element CloneElementInto(SceneDocument? targetDocument, JsonObject elementNode, Dictionary<Guid, Guid>? idMap = null) {
        var reader = new Reader(registry, cloneInto: targetDocument, idMap: idMap, clone: true);
        return reader.ReadElement(elementNode);
    }
}
