using System.Text.Json;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Scene;

public sealed partial class SceneSerializer {
    // Copy only the requested subtrees. Keeping the plugin codec as the source of
    // truth means new component fields and opaque extension data travel together.
    public Element[] DuplicateSiblings(SceneDocument document, IReadOnlyList<Element> sources) {
        if (sources.Count == 0)
            return [];
        var parent = sources[0].Parent;
        if (parent == null || sources.Any(source => source.Parent != parent))
            throw new ArgumentException("Only attached siblings can be duplicated.", nameof(sources));
        var root = (Element)parent;
        while (root.Parent is Element ancestor)
            root = ancestor;
        if (root != document.Root)
            throw new ArgumentException("The sources must belong to the document.", nameof(sources));

        var selected = sources.ToHashSet(ReferenceEqualityComparer.Instance);
        var cloner = new CloneContext(registry);
        var reader = new Reader(registry, cloneInto: document, idMap: cloner.CloneIds);
        var context = new DriverStateContext(registry);
        var children = parent.Children;
        var prepared = new List<SiblingCopy>(selected.Count);
        for (int index = 0; index < children.Count; index++) {
            var source = children[index];
            if (!selected.Contains(source))
                continue;
            var copy = reader.ReadElement(WriteElement(document, source, 0, context));
            var placements = new List<(Arrangement Layout, Placement Value)>();
            foreach (var (layout, values) in children.Placements) {
                if (!values.TryGetValue(source.Id, out var placement))
                    continue;
                var value = layout.CreatePlacement() ?? throw new JsonException("Layout does not support placements.");
                var entry = layout is MissingArrangement ? null : registry[layout].Placement;
                reader.ReadPlacement(WritePlacement(document, placement, entry, context), value, entry);
                placements.Add((layout, value));
            }
            prepared.Add(new SiblingCopy(index, copy, placements));
        }

        // Only structural IDs are local to the copy. Signal and variable links stay shared.
        foreach (var item in prepared) {
            cloner.RemapReferences(item.Element);
            foreach (var (_, placement) in item.Placements) cloner.RemapReferences(placement);
        }
        document.Board = cloner.CopyLayout(document.Board);

        // Prepare the whole selection before editing. Presenters resolve placement
        // synchronously during insertion, so seed every layout before notification.
        for (int i = 0; i < prepared.Count; i++) {
            var (index, copy, placements) = prepared[i];
            foreach (var (layout, value) in placements)
                children.Remember(layout).Add(copy.Id, value);
            children.Insert(index + i + 1, copy);
        }
        return [..prepared.Select(item => item.Element)];
    }

    readonly record struct SiblingCopy(int Index, Element Element, List<(Arrangement Layout, Placement Value)> Placements);
}
