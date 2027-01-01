using System.Collections.Immutable;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Scene;

internal sealed partial class BlockEdits {
    internal void AddNode(SignalNode node, BlockPosition position) {
        ValidateNode(_doc, _registry, node);
        var board = _doc.Board;
        _doc.Board = board with { Nodes = board.Nodes.Add(node), Layout = board.Layout.Add(new(node.Id), position) };
    }

    internal static void ValidateNode(SceneDocument document, PluginRegistry registry, SignalNode node) {
        var board = document.Board;
        if (node.Outputs.IsDefaultOrEmpty || board.Nodes.Any(n => n.Id == node.Id))
            throw new InvalidOperationException("信号节点无输出或已存在。");
        if (node.HostId is { } host && SceneBlocks.Project(document, registry).GetValueOrDefault(new(host))?.Model is not Element)
            throw new InvalidOperationException("信号宿主必须属于当前文档。");
        if (node.Outputs.Any(v => v.Owner != null || v.IsExposed || v.Id == node.Id || board.Outputs.Any(existing => existing.Id == v.Id)) ||
            node.Outputs.Select(v => v.Id).Distinct().Count() != node.Outputs.Length)
            throw new InvalidOperationException("输出已绑定或标识重复。");
        if (node.HostId == null && node.Outputs.Any(v => DriverTree.Walk(v.Drivers).Any(d =>
            registry.FindDriver(d.SourceId)?.Scope == DriverSourceScope.Host)))
            throw new InvalidOperationException("此信号需要明确的宿主组件。");
        DriverGraph.ValidateAcyclic(document.Variables.Concat(board.Outputs).Concat(node.Outputs));
    }

    internal static DriverStack Input(SceneBlock block, string field) => block.Model is Driver d
        ? d.GetStack(field) : block.Model.Drivers.For(field);

    internal static VariableDriver? Incoming(SceneBlock target, string field) =>
        (target.Model is Driver d ? d.Stack(field) : target.Model.Drivers.Get(field)).FirstOrDefault() as VariableDriver;

    // An explicit conversion downstream of the cable may change the final field type.
    internal DriverSlot Inlet(SceneBlock block, DriverSlot slot) {
        if (Incoming(block, slot.Id) is not { VariableId: Guid id } wire) return slot;
        var source = (wire.PortKind.HasValue ? _doc.Board.Outputs : _doc.Variables).FirstOrDefault(v => v.Id == id);
        var kind = wire.PortKind ?? source?.Kind ?? slot.Kind;
        if (kind == slot.Kind && kind != DriverValueKind.Resource) return slot;
        return slot with { Kind = kind, Constraint = source?.Value.Constraint ?? slot.Constraint };
    }

    internal string? ConnectionIssue(SceneVariable source, SceneBlock target, DriverSlot input) {
        if (target.Element?.IsEffectivelyLocked() == true) return "组件已锁定";
        input = Inlet(target, input);
        if (source.Kind != input.Kind) return $"需要{DriverMath.KindLabel(input.Kind)}输入";
        if (input.Kind == DriverValueKind.Resource && (input.Constraint == null || source.Value.Constraint == null ||
            input.Constraint.AcceptsOutput(source.Value.Constraint) == ResourceCompatibility.Incompatible)) return "资源类型不兼容";
        var values = _doc.Variables.Concat(_doc.Board.Outputs);
        if (!values.Contains(source)) return "不能跨预置连接内部输出";
        var owner = target.Model;
        while (owner.ParentNode is { } parent) owner = parent;
        if (owner is SceneVariable destination && DriverGraph.WouldCreateCycle(values, destination.Id, source.Id)) return "不能创建循环依赖";
        var first = (target.Model is Driver d ? d.Stack(input.Id) : target.Model.Drivers.Get(input.Id)).FirstOrDefault();
        if (first != null && first is not VariableDriver && _registry.FindDriver(first.SourceId) is { } entry &&
            entry.TransparentStack == null && !entry.Signature(first).Input.ReadsInput) return "首个操作已有独立信号源，请先移除或提取该操作";
        return null;
    }

    internal void Connect(SceneVariable source, SceneBlock target, string field) {
        var input = target.Inputs.Single(i => i.Id == field);
        if (ConnectionIssue(source, target, input) is { } issue) throw new InvalidOperationException(issue);
        var stack = Input(target, field);
        var wire = new VariableDriver(source.Id) { PortKind = _doc.Variables.Contains(source) ? null : source.Kind };
        stack.Operations = Incoming(target, field) != null ? stack.Operations.SetItem(0, wire) : stack.Operations.Insert(0, wire);
    }

    internal static void Disconnect(SceneBlock target, string field) {
        if (Incoming(target, field) == null) return;
        var stack = Input(target, field);
        stack.Operations = stack.Operations.RemoveAt(0);
    }

    internal void DeleteNode(SignalNode node) {
        var ids = node.Outputs.Select(v => v.Id).ToHashSet();
        var wires = new List<Driver>();
        ContentGraph.Walk(_doc, _registry, hit => {
            if (hit.Model is VariableDriver { PortKind: not null, VariableId: Guid id } wire && ids.Contains(id)) wires.Add(wire);
        });
        foreach (var wire in wires) {
            var stack = wire.Parent!;
            stack.Operations = stack.Operations.Remove(wire);
        }
        var board = _doc.Board;
        _doc.Board = board with { Nodes = board.Nodes.Remove(node), Layout = board.Layout.Remove(new(node.Id)) };
    }
}
