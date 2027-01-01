using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

internal sealed partial class BlockEdits {
    internal SignalNode Extract(SceneBlock target, DriverSlot input, int through, BlockPosition position) {
        var block = SceneBlocks.Project(_doc, _registry, session.Services.Get<IPrefabResolver>()).GetValueOrDefault(target.Id);
        if (block == null || block.Model != target.Model) throw new InvalidOperationException("操作不属于当前文档。");
        if (block.Element?.IsEffectivelyLocked() == true) throw new InvalidOperationException("组件已锁定。");
        var slot = block.Model is Driver driver
            ? driver.GetFields().SingleOrDefault(f => f.Id == input.Id && f.Drivable)?.CreateBoundDriverSlot()
            : block.Inputs.SingleOrDefault(s => s.Id == input.Id);
        if (slot?.ReadBase == null || slot.Kind != input.Kind || slot.Constraint != input.Constraint)
            throw new InvalidOperationException("输入端口已变化或无法读取基础值。");
        var stack = Input(block, slot.Id);
        var operations = stack.Operations;
        if ((uint)through >= (uint)operations.Count) throw new InvalidOperationException("请选择要提取的操作。");
        var basis = slot.ReadBase(block.Model);
        if (basis.Kind != slot.Kind || basis.Constraint != slot.Constraint ||
            basis.Kind == DriverValueKind.Resource && basis.Constraint is not { IsUnresolved: false })
            throw new InvalidOperationException("输入基础值或资源约束无效。");

        var prefix = operations.GetRange(0, through + 1);
        var remainder = operations.RemoveRange(0, through + 1);
        bool? readsBase = null;
        var result = Infer(prefix, basis);
        if (readsBase == null) throw new InvalidOperationException("提取范围内没有生效的操作。");
        if (block.Model is SceneVariable { IsExposed: true } && readsBase.Value)
            throw new InvalidOperationException("提取会丢失公开变量的基础值覆盖。");
        // The next operation's explicit resource constraint takes precedence over the
        // target's rule, e.g. a collection before playback on a single-file property.
        if (result.Kind == DriverValueKind.Resource && basis.Constraint != null) {
            var next = remainder.FirstOrDefault(d => d.IsEnabled && _registry.FindDriver(d.SourceId)?.Bypass?.Invoke(d) != true);
            if (next == null || _registry.FindDriver(next.SourceId)?.InputConstraint == null) {
                CheckResource(result, basis.Constraint);
                result = basis;
            }
        }
        var final = Infer(remainder, result);
        if (final.Kind != slot.Kind) throw new InvalidOperationException("驱动栈输出类型不匹配。");
        CheckResource(final, slot.Constraint);

        Guid? host = null;
        if (DriverTree.Walk(prefix).Any(d => _registry.FindDriver(d.SourceId)?.Scope == DriverSourceScope.Host)) {
            var owner = block.Model;
            while (owner.ParentNode is { } parent) owner = parent;
            host = block.Element?.Id ?? _doc.Board.Nodes.FirstOrDefault(n => n.Outputs.Any(v => v == owner))?.HostId
                ?? throw new InvalidOperationException("此信号需要明确的宿主组件。");
        }

        var output = new SceneVariable { Name = slot.Label, Kind = result.Kind, Value = result.SameType(basis) ? basis : result };
        SceneVariable? seed = null;
        if (!result.SameType(basis) && readsBase.Value) {
            // A variable starts and ends with the same type. Keep a differently typed input
            // on this node so the first operation still sees the original undriven value.
            if (DriverTree.Walk(prefix).Count() >= DriverTree.MaxNodes)
                throw new InvalidOperationException("添加基础值后将超过操作数量上限。");
            seed = new SceneVariable { Name = "基础值", Kind = basis.Kind, Value = basis };
            prefix = prefix.Insert(0, new VariableDriver(seed.Id) { PortKind = seed.Kind });
        }
        var node = new SignalNode(Guid.NewGuid(), slot.Label, seed == null ? [output] : [output, seed], host);
        AddNode(node, position);
        // Both stacks must be captured before the move so replay detaches both parents first.
        session.History.ObserveBoard();
        stack.Operations = remainder.Insert(0, new VariableDriver(output.Id) { PortKind = output.Kind });
        output.Drivers.For(SceneVariable.ValueTarget).Operations = prefix;
        return node;

        DriverValue Infer(IEnumerable<Driver> steps, DriverValue current) {
            foreach (var op in steps) {
                if (!op.IsEnabled) continue;
                if (op is VariableDriver wire) {
                    var sources = wire.PortKind.HasValue ? _doc.Board.Outputs : _doc.Variables;
                    var source = sources.FirstOrDefault(v => v.Id == wire.VariableId);
                    if (source == null || wire.PortKind.HasValue && wire.PortKind != source.Kind)
                        throw new InvalidOperationException("变量或信号端口已缺失或类型已变化。");
                    readsBase ??= false;
                    current = OutputType(source.Kind, source.Value.Constraint);
                    continue;
                }
                if (op is MissingDriver || _registry.FindDriver(op.SourceId) is not { } entry)
                    throw new InvalidOperationException("无法推断缺失操作的输出类型。");
                if (entry.Bypass?.Invoke(op) == true) continue;
                if (entry.TransparentStack is { } key) {
                    current = Infer(op.Stack(key), current);
                    continue;
                }
                var signature = entry.Signature(op);
                if (!signature.Input.Accepts(current.Kind)) throw new InvalidOperationException("操作输入类型不匹配。");
                CheckResource(current, entry.InputConstraint);
                readsBase ??= signature.Input.ReadsInput;
                current = OutputType(signature.Output, entry.OutputConstraint ?? current.Constraint);
            }
            return current;
        }
    }

    static DriverValue OutputType(DriverValueKind kind, ResourceConstraint? constraint) {
        if (kind != DriverValueKind.Resource) return DriverValue.DefaultFor(kind);
        if (constraint == null || constraint.IsUnresolved) throw new InvalidOperationException("缺少资源约束。");
        return DriverValue.FromResource(constraint, null);
    }

    static void CheckResource(DriverValue value, ResourceConstraint? required) {
        if (required != null && (value.Constraint == null || required.IsUnresolved ||
            required.AcceptsOutput(value.Constraint) == ResourceCompatibility.Incompatible))
            throw new InvalidOperationException("资源类型不兼容。");
    }
}
