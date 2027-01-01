using System.Collections.Immutable;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

internal static class BlockSelection {
    // Nodes are the unit of ownership, even if only one of their outputs is consumed.
    internal static (SceneVariable[] Variables, BlockBoard Board) Collect(SceneDocument source, Element root, PluginRegistry registry) {
        var board = source.Board;
        if (board.IsEmpty) return (ContentGraph.VariableClosure([root], source, registry), board);

        var variables = source.Variables.ToDictionary(v => v.Id);
        var ports = new Dictionary<Guid, SignalNode>();
        foreach (var node in board.Nodes)
            foreach (var output in node.Outputs) ports.Add(output.Id, node);
        HashSet<Guid> needed = [];
        Queue<ModelNode> pending = new();
        pending.Enqueue(root);
        HashSet<Guid> elements = [];
        if (!board.Layout.IsEmpty || board.Nodes.Any(n => n.HostId.HasValue)) {
            ContentGraph.WalkSubtree(root, registry, visit => {
                if (visit.Model is Element element) elements.Add(element.Id);
                Include(visit);
            });
            foreach (var node in board.Nodes)
                if (node.HostId is { } host && elements.Contains(host) && needed.Add(node.Id))
                    foreach (var output in node.Outputs) pending.Enqueue(output);
        }
        while (pending.TryDequeue(out var model)) ContentGraph.VisitReferences(model, registry, Follow);

        var locals = source.Variables.Where(v => needed.Contains(v.Id)).ToArray();
        var nodes = board.Nodes.FindAll(n => needed.Contains(n.Id));
        var selected = new BlockBoard { Nodes = nodes };
        ValidateHosts(nodes, elements);
        if (!board.Layout.IsEmpty) {
            foreach (var v in locals) ContentGraph.WalkSubtree(v, registry, Include);
            foreach (var output in selected.Outputs) ContentGraph.WalkSubtree(output, registry, Include);
            // The selected root's placement belongs to its outer container.
            selected = selected with { Layout = board.Layout.Where(p => needed.Contains(p.Key.Owner) &&
                (p.Key.Owner != root.Id || !p.Key.Path.StartsWith('@'))).ToImmutableDictionary() };
        }
        return (locals, selected);

        void Follow(ContentReferenceHit hit) {
            if (hit.Reference.TargetId is not { } id) return;
            if (hit.Reference.Kind == ReferenceKind.Variable && variables.TryGetValue(id, out var variable) && needed.Add(id))
                pending.Enqueue(variable);
            if (hit.Reference.Kind == ReferenceKind.Port && ports.TryGetValue(id, out var node) && needed.Add(node.Id))
                foreach (var output in node.Outputs) pending.Enqueue(output);
        }

        void Include(ContentNodeVisit visit) {
            if (Identity(visit.Model) is { } id) needed.Add(id);
        }
    }

    // A replacement removes the old host subtree. Only host-bound nodes move with
    // it. Global signals can still have other consumers and stay in the scene.
    internal static BlockBoard ForReplacement(SceneDocument source, Element original, Element replacement, PluginRegistry registry) {
        var board = source.Board;
        if (board.IsEmpty) return board;
        HashSet<Guid> removed = [];
        HashSet<ModelNode> local = new(ReferenceEqualityComparer.Instance);
        void Include(ContentNodeVisit visit) {
            local.Add(visit.Model);
            if (Identity(visit.Model) is { } id) removed.Add(id);
        }
        ContentGraph.WalkSubtree(original, registry, Include);
        var nodes = board.Nodes;
        if (original is IContainer) {
            HashSet<Guid> movedPorts = [];
            foreach (var node in nodes) {
                if (node.HostId is not { } host || !removed.Contains(host)) continue;
                removed.Add(node.Id);
                foreach (var output in node.Outputs) {
                    movedPorts.Add(output.Id);
                    ContentGraph.WalkSubtree(output, registry, Include);
                }
            }
            if (movedPorts.Count != 0) {
                ContentGraph.VisitReferences(source, registry, hit => {
                    if (hit.Reference is { Kind: ReferenceKind.Port, TargetId: { } port } &&
                        movedPorts.Contains(port) && !local.Contains(hit.Owner))
                        throw new InvalidOperationException("选区外仍在使用绑定到内部组件的信号，请先断开外部连线。");
                });
                nodes = nodes.RemoveAll(n => removed.Contains(n.Id));
            }
        } else if (nodes.Any(n => n.HostId == original.Id)) {
            nodes = nodes.ConvertAll(n => n.HostId == original.Id ? n with { HostId = replacement.Id } : n);
        }
        var layout = board.Layout.ToBuilder();
        foreach (var (key, position) in board.Layout) {
            if (!removed.Contains(key.Owner)) continue;
            layout.Remove(key);
            if (key.Owner == original.Id && (key.Path.Length == 0 || key.Path[0] == '@'))
                layout[key with { Owner = replacement.Id }] = position;
        }
        return board with { Nodes = nodes, Layout = layout.ToImmutable() };
    }

    internal static void ValidateHosts(SceneDocument document, PluginRegistry registry) {
        if (!document.Board.Nodes.Any(n => n.HostId.HasValue)) return;
        HashSet<Guid> elements = [];
        ContentGraph.Walk(document, registry, visit => {
            if (visit.Model is Element element) elements.Add(element.Id);
        });
        ValidateHosts(document.Board.Nodes, elements);
    }

    static void ValidateHosts(IEnumerable<SignalNode> nodes, HashSet<Guid> elements) {
        foreach (var node in nodes)
            if (node.HostId is { } id && !elements.Contains(id))
                throw new InvalidOperationException($"信号「{node.Name}」依赖选区外的组件，请将宿主一起选中或改用公开参数。");
    }

    internal static Guid? Identity(ModelNode model) => model switch {
        Element e => e.Id,
        Modifier m => m.Id,
        Arrangement a => a.Id,
        OwnedModel owned => owned.Id,
        SceneVariable v => v.Id,
        Driver d => d.Id,
        _ => null
    };
}
