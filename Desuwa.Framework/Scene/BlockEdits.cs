using System.Collections.Immutable;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

// The caller wraps one user gesture in the workspace structural edit boundary.
internal sealed partial class BlockEdits(SceneSession session) {
    readonly SceneDocument _doc = session.Document;
    readonly PluginRegistry _registry = session.Registry;
    internal void Edit(Action change, IReadOnlyList<Element>? selection = null, IReadOnlyList<Element>? selectAfter = null) =>
        session.History.ApplyAtomic(null, selection ?? [], change, selectAfter);

    bool Contains(Element element) {
        while (element.Parent is Element parent) element = parent;
        return element == _doc.Root || _doc.Board.Detached.Any(d => d.Model == element);
    }

    internal void Position(BlockId id, BlockPosition position) {
        var board = _doc.Board;
        _doc.Board = board with { Layout = board.Layout.SetItem(id, position) };
    }

    static string LayoutType(Arrangement layout, PluginRegistry registry) =>
        layout is MissingArrangement missing ? missing.OriginalType : registry[layout].Id;

    DetachedBlock Snapshot(ModelNode model) {
        if (_doc.Board.Detached.FirstOrDefault(b => b.Model == model) is { } saved) return saved;
        if (model is Modifier { Owner: { } owner } modifier)
            return new(modifier, owner.Id, owner.Modifiers.IndexOf(modifier), []);
        if (model is not Element { Parent: { } parent } element) throw new InvalidOperationException("根与固定属性不可拆卸。");
        var slots = ImmutableArray.CreateBuilder<SavedPlacement>();
        foreach (var (layout, map) in parent.Children.Placements)
            if (map.TryGetValue(element.Id, out var value)) slots.Add(new(layout.Id, LayoutType(layout, _registry), value));
        return new(element, ((Element)parent).Id, parent.Children.IndexOf(element), slots.ToImmutable());
    }

    internal string? Issue(SceneBlock block, Element? destination) {
        if (!block.Removable) return "根与固定属性不可拆卸";
        if (block.Element?.IsEffectivelyLocked() == true || destination?.IsEffectivelyLocked() == true) return "组件已锁定";
        if (block.Element is { } element && !Contains(element)) return "组件不属于当前文档";
        if (destination == null) return null;
        if (!Contains(destination)) return "不能跨预置移动内部组件";
        if (block.Model is Modifier modifier) return modifier.Owner == destination ? null : _registry.ModifierIssue(destination, _registry[modifier]);
        if (destination is not IContainer) return "目标不接受子组件";
        for (var p = destination; p != null; p = p.Parent as Element)
            if (p == block.Model) return "不能把容器放回它自身或后代";
        return null;
    }

    internal void Move(SceneBlock block, Element? destination, int index, BlockPosition position = default) {
        if (Issue(block, destination) is { } error) throw new InvalidOperationException(error);
        var saved = Snapshot(block.Model);
        if (destination != null && block.Model is Element { Parent: { } same } && same == destination) {
            same.Children.Move(saved.Index, Math.Clamp(index, 0, same.Children.Count - 1));
            return;
        }
        if (destination != null && block.Model is Modifier m && m.Owner == destination) {
            destination.Modifiers.Move(saved.Index, Math.Clamp(index, 0, destination.Modifiers.Count - 1));
            return;
        }
        RemoveFromOwner(block.Model);
        var board = _doc.Board;
        if (destination == null) {
            _doc.Board = board with { Detached = board.Detached.Add(saved), Layout = board.Layout.SetItem(block.Id, position) };
            return;
        }
        if (board.Layout.ContainsKey(block.Id)) _doc.Board = board with { Layout = board.Layout.Remove(block.Id) };
        if (block.Model is Modifier modifier) {
            destination.Modifiers.Insert(Math.Clamp(index, 0, destination.Modifiers.Count), modifier);
            return;
        }
        var child = (Element)block.Model;
        var container = (IContainer)destination;
        var children = container.Children;
        children.PrepareChange();
        foreach (var slot in saved.Placements.OrderByDescending(s => s.LayoutId == container.Arrangement.Id)) {
            var layout = children.Placements.Keys.FirstOrDefault(a => a.Id == slot.LayoutId);
            if (layout == null && LayoutType(container.Arrangement, _registry) == slot.LayoutType &&
                !children.Remember(container.Arrangement).ContainsKey(child.Id)) layout = container.Arrangement;
            if (layout == null) {
                layout = (_registry.Find(slot.LayoutType) as ArrangementRegistration)?.Create()
                    ?? new MissingArrangement { OriginalType = slot.LayoutType };
                if (saved.ParentId == destination.Id) layout.Id = slot.LayoutId;
            }
            children.Remember(layout).Add(child.Id, slot.Value);
        }
        children.Insert(Math.Clamp(index, 0, children.Count), child);
    }

    void RemoveFromOwner(ModelNode model) {
        if (model is Element { Parent: { } parent } element) parent.Children.Remove(element);
        else if (model is Modifier { Owner: { } owner } modifier) owner.Modifiers.Remove(modifier);
        else {
            var board = _doc.Board;
            var saved = board.Detached.Single(b => b.Model == model);
            _doc.Board = board with { Detached = board.Detached.Remove(saved) };
        }
    }

    internal void Restore(SceneBlock block) {
        var saved = _doc.Board.Detached.Single(d => d.Model == block.Model);
        if (SceneBlocks.Project(_doc, _registry).GetValueOrDefault(new(saved.ParentId))?.Model is not Element parent)
            throw new InvalidOperationException("原父级已删除，请拖到另一个插槽。");
        Move(block, parent, saved.Index);
    }

    internal void Delete(SceneBlock block) {
        if (Issue(block, null) is { } error) throw new InvalidOperationException(error);
        RemoveModel(block.Model);
    }

    internal void RemoveElement(Element element) => RemoveModel(element);

    void RemoveModel(ModelNode model) {
        HashSet<Guid> removed = [];
        ContentGraph.WalkSubtree(model, _registry, visit => {
            if (BlockSelection.Identity(visit.Model) is { } id) removed.Add(id);
        });
        foreach (var node in _doc.Board.Nodes)
            if (node.HostId is { } host && removed.Contains(host)) DeleteNode(node);
        RemoveFromOwner(model);
        var board = _doc.Board;
        _doc.Board = board with { Layout = board.Layout.RemoveRange(board.Layout.Keys.Where(k => removed.Contains(k.Owner))) };
    }

    internal ModelNode Duplicate(SceneBlock block, BlockPosition position) {
        var original = Snapshot(block.Model);
        var clone = new CloneContext(_registry) { TargetDocument = _doc };
        var copy = clone.CloneDetached(_doc, original) with { Index = original.Index + 1 };
        var model = copy.Model;
        var board = clone.CopyLayout(_doc.Board);
        _doc.Board = board with { Detached = board.Detached.Add(copy) };
        Position(new(model is Element e ? e.Id : ((Modifier)model).Id), position);
        return model;
    }
}
