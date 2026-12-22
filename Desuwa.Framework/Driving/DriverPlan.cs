using System.Collections.Immutable;

namespace Desuwa.Framework.Driving;

public readonly record struct DriverResult(DriverValue Input, DriverValue Output, string? Issue = null);

internal sealed partial class DriverEngine {
    sealed class Plan {
        internal static readonly Plan Empty = new();
        Plan() {
            _owner = null!;
            _engine = null!;
            Drivers = [];
        }

        readonly Dictionary<Guid, StepNode> _nodes = [];
        readonly Dictionary<string, StackPlan> _targets = new(StringComparer.Ordinal);
        readonly DriverEngine _engine;
        readonly IDrivable _owner;
        internal ImmutableList<ValueDriver> Drivers { get; }
        internal bool UsesVariables { get; private set; }
        internal bool HasContainers { get; private set; }
        bool _hovered, _more;
        internal bool Pending { get; private set; }
        double _dt;

        sealed class StackPlan(DriverValueKind input, DriverValueKind output, StepNode[] steps) {
            internal readonly DriverValueKind InputKind = input, OutputKind = output;
            internal readonly StepNode[] Steps = steps;
            internal DriverSlot? Slot;
            internal DriverParameter? Parameter;
            internal DriverValue? Input;
            internal DriverValue Output;
            internal bool Requested, Active, Always, Invalid, Sampled;
            internal string? Issue;
        }

        sealed class StepNode(Plan plan, ValueDriver driver, SourceState? source) : IDriverInvocation {
            internal readonly ValueDriver Driver = driver;
            internal readonly SourceState? Source = source;
            internal Dictionary<string, StackPlan>? Stacks;
            internal bool HasParameters;
            internal DriverResult? Result;
            internal bool Sampled;
            internal DriverInput Input;
            internal DriverValueKind Output;
            internal string? Error;
            internal bool Skip;
            public string? Issue { get; set; }

            public DriverValue Parameter(DriverParameter parameter) =>
                HasParameters && Stacks!.TryGetValue(parameter.StackId, out var stack)
                    ? stack.Output : Driver.Parameter(parameter);

            // Resolve before calling the source: a pending branch must not advance its state with a provisional value.
            internal void ResolveParameters() {
                foreach (var stack in Stacks!.Values) {
                    if (stack.Parameter is not { } definition) continue;
                    var value = Evaluate(stack, stack.Input!.Value);
                    if (plan.Pending || Issue != null) return;
                    if (value.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
                        stack.Output = value.Clamp(definition.Min, definition.Max);
                    else if (!definition.Accepts(value)) {
                        Issue = "参数值无效";
                        return;
                    }
                }
            }

            public DriverValue EvaluateStack(string id, DriverValue input) {
                if (Issue != null || plan.Pending) return input;
                if (Stacks == null || !Stacks.TryGetValue(id, out var stack) || input.Kind != stack.InputKind) {
                    Issue = "子栈或输入类型无效";
                    return input;
                }
                return Evaluate(stack, input);
            }

            DriverValue Evaluate(StackPlan stack, DriverValue input) {
                if (stack.Requested) {
                    if (stack.Input != input) Issue = "同一子栈不能重复传入不同输入";
                    return stack.Output;
                }
                stack.Requested = true;
                stack.Input = input;
                if (!stack.Active && stack.Steps.Length != 0) {
                    plan.Pending = true;
                    return stack.Output = input;
                }
                stack.Output = plan.Execute(stack, input);
                if (!plan.Pending) Issue = stack.Issue;
                return stack.Output;
            }

            internal void Finish() {
                if (Stacks == null) return;
                foreach (var stack in Stacks.Values) {
                    if (!stack.Always && stack.Requested != stack.Active && (stack.Requested || !plan.Pending)) {
                        stack.Active = stack.Requested;
                        if (!stack.Active) Clear(stack);
                        if (stack.Steps.Length != 0) plan._engine._branchesChanged = true;
                    }
                    if (stack.Always && !stack.Requested && stack.Sampled) Clear(stack);
                    stack.Sampled = stack.Requested && !plan.Pending;
                    stack.Requested = false;
                }
            }
        }

        internal Plan(DriverEngine engine, IDrivable owner, IReadOnlyDictionary<string, DriverSlot>? slots, Plan? previous) {
            _engine = engine;
            _owner = owner;
            Drivers = owner.Drivers;
            if (previous is { Drivers.Count: > 0 }) engine._surface.Session.DriverPhases.Prune(owner);
            foreach (var group in Drivers.GroupBy(d => d.Target)) {
                var slot = slots?.GetValueOrDefault(group.Key);
                var kind = owner is SceneVariable variable ? variable.Kind : slot?.Kind;
                if (kind == null) continue;
                var stack = Compile(group, kind.Value, kind.Value);
                stack.Slot = slot;
                _targets.Add(group.Key, stack);
            }

            StackPlan Compile(IEnumerable<ValueDriver> drivers, DriverValueKind input, DriverValueKind? output) {
                var kind = input;
                var steps = new List<StepNode>();
                foreach (var d in drivers) {
                    var source = engine._sources.GetValueOrDefault(d.SourceId);
                    var descriptor = source?.Factory.Descriptor;
                    var node = new StepNode(this, d, source);
                    _nodes.Add(d.Id, node);
                    steps.Add(node);
                    UsesVariables |= d.SourceId == DriverSources.Variable;
                    node.Skip = !d.Enabled || descriptor?.Bypass?.Invoke(d) == true ||
                        descriptor?.LiveOnly == true && engine._surface.Session.IsPreview;
                    if (node.Skip) continue;
                    if (d.SourceId == DriverSources.Variable) {
                        if (d.VariableId is not { } id || !engine._varById.TryGetValue(id, out var v)) {
                            node.Error = "变量已缺失";
                            continue;
                        }
                        node.Output = v.Kind;
                    } else if (descriptor != null) {
                        var signature = descriptor.Signature(d);
                        node.Input = descriptor.TransparentStack != null ? kind : signature.Input;
                        if (!node.Input.Accepts(kind)) {
                            node.Error = $"需要{DriverMath.KindLabel(node.Input.Kind!.Value)}输入";
                            continue;
                        }
                        node.Output = signature.Output;
                        foreach (var child in descriptor.Stacks) {
                            var list = d.Stack(child.Id);
                            if (list.Count > child.MaxCount) {
                                node.Error = "子栈超出容量";
                                break;
                            }
                            var transparent = descriptor.TransparentStack == child.Id;
                            var stack = transparent ? Compile(list, kind, null) : Compile(list, child.InputKind, child.OutputKind);
                            if (transparent) node.Output = stack.OutputKind;
                            stack.Always = stack.Active = child.AlwaysEvaluate;
                            (node.Stacks ??= new(StringComparer.Ordinal)).Add(child.Id, stack);
                        }
                        if (node.Error != null) continue;
                        if (d.Stacks.Count != 0) {
                            foreach (var parameter in descriptor.Parameters) {
                                if (!parameter.Drivable || parameter.Visible?.Invoke(d) == false) continue;
                                var id = parameter.StackId;
                                if (!d.Stacks.TryGetValue(id, out var list) || list.Count == 0) continue;
                                var basis = d.Parameter(parameter);
                                var stack = Compile(list, basis.Kind, basis.Kind);
                                stack.Always = stack.Active = true;
                                stack.Parameter = parameter;
                                stack.Input = basis;
                                (node.Stacks ??= new(StringComparer.Ordinal)).Add(id, stack);
                                node.HasParameters = true;
                            }
                        }
                        HasContainers |= node.Stacks != null;
                    } else {
                        node.Error = "操作已缺失";
                        continue;
                    }
                    if (previous != null && previous._nodes.TryGetValue(d.Id, out var old) && old.Driver.SourceId == d.SourceId &&
                        old.Result is { Issue: null } result && result.Output.Kind == node.Output)
                        node.Result = result;
                    kind = node.Output;
                }
                return new(input, output ?? kind, steps.ToArray()) { Invalid = output != null && kind != output };
            }
        }

        internal void Mark(Action<ValueDriver> visit) {
            foreach (var stack in _targets.Values) MarkStack(stack);
            void MarkStack(StackPlan stack) {
                if (stack.Invalid) return;
                foreach (var node in stack.Steps) {
                    if (node.Skip || node.Error != null || !_engine.IsEnabled(_owner, node.Driver)) continue;
                    visit(node.Driver);
                    if (node.Stacks != null)
                        foreach (var child in node.Stacks.Values)
                            if (child.Active) MarkStack(child);
                }
            }
        }

        internal bool TryRead(Guid id, string? branch, out DriverResult result) {
            result = default;
            if (!_nodes.TryGetValue(id, out var node) || !node.Sampled || node.Result is not { } last) return false;
            if (branch == null) {
                result = last;
                return true;
            }
            if (node.Stacks == null || !node.Stacks.TryGetValue(branch, out var stack) ||
                !stack.Sampled || stack.Input is not { } input) return false;
            result = new(input, stack.Output, stack.Issue);
            return true;
        }

        internal bool Run(bool hovered, double dt, ref bool needsMore) {
            Pending = false;
            _hovered = hovered;
            _dt = dt;
            _more = false;
            bool changed = false;
            foreach (var stack in _targets.Values) {
                var basis = _owner is SceneVariable v ? v.Value : stack.Slot?.ReadBase?.Invoke(_owner) ?? stack.Input;
                if (basis is not { } input) continue;
                var result = Execute(stack, input);
                if (Pending) break;
                changed |= stack.Input == null || stack.Output != result;
                stack.Input = input;
                stack.Output = result;
            }
            needsMore |= _more;
            return changed;
        }

        internal DriverValue Get(string target, DriverValue basis, bool hovered = false) {
            if (!_targets.TryGetValue(target, out var stack)) return basis;
            if (stack.Input != basis) {
                _hovered = hovered;
                _dt = 0;
                _more = false;
                var output = Execute(stack, basis);
                stack.Input = basis;
                stack.Output = Pending ? basis : output;
                if (_more || _engine._branchesChanged) _engine.EnsureTicking();
            }
            return stack.Output;
        }

        static void Clear(StackPlan stack) {
            foreach (var node in stack.Steps) {
                node.Result = null;
                if (node.Stacks != null)
                    foreach (var child in node.Stacks.Values) {
                        child.Active = child.Always;
                        Clear(child);
                    }
            }
        }

        DriverValue Execute(StackPlan stack, DriverValue input) {
            var current = input;
            stack.Issue = stack.Invalid ? "栈输出类型不匹配" : null;
            foreach (var node in stack.Steps) {
                var d = node.Driver;
                if (node.Skip || !_engine.IsEnabled(_owner, d)) {
                    if (node.Result != null && node.Stacks != null)
                        foreach (var child in node.Stacks.Values) Clear(child);
                    node.Result = null;
                    node.Finish();
                    continue;
                }
                node.Issue = node.Error;
                var output = current;
                if (stack.Invalid) node.Issue ??= "栈输出类型不匹配";
                else if (!node.Input.Accepts(current.Kind))
                    node.Issue ??= "输入类型不匹配";
                if (node.HasParameters && node.Issue == null) node.ResolveParameters();
                if (node.Issue == null && !Pending) {
                    if (d.VariableId is { } id && d.SourceId == DriverSources.Variable) {
                        if (_engine._pendingVars.Contains(id)) Pending = true;
                        else if (!_engine._demandedVars.Contains(id) || !_engine._varValues.TryGetValue(id, out output))
                            node.Issue = "变量不可用";
                    } else if (node.Source is { Active: true } source) {
                        var context = new DriverSampleContext(node, _owner, d, node.Input.ReadsInput ? current : null,
                            node.Result is { Issue: null } last ? last.Output : null,
                            _dt, _hovered, _engine._surface.NormalizedPointer);
                        output = source.Instance.Sample(context, out var more);
                        _more |= more;
                    } else node.Issue = "操作未激活";
                    if (output.Kind != node.Output) node.Issue ??= "输出类型不匹配";
                }
                node.Finish();
                if (Pending) return input;
                if (node.Issue != null) {
                    // At the root, bypass only the failed step. A child failure invalidates its container.
                    stack.Issue ??= node.Issue;
                    output = current;
                }
                node.Result = new(current, output, node.Issue);
                node.Sampled = true;
                current = output;
            }
            if (current.Kind == stack.OutputKind) return current;
            stack.Issue ??= "栈输出类型不匹配";
            return input;
        }
    }
}
