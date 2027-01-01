using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public readonly record struct DriverResult(DriverValue Input, DriverValue Output, string? Issue = null);

internal sealed partial class DriverEngine {
    CancellationTokenSource? _resourceLifetime;

    // One cached decision per step. A late probe can never install an earlier publication.
    sealed class ResourceCheck {
        ResourceReference? _reference;
        ResourceConstraint? _source, _target;
        CancellationTokenSource? _pending;
        string? _issue;

        internal string? Check(DriverEngine engine, ResourceConstraint source, ResourceConstraint target, ResourceReference? reference) {
            if (_reference == reference && _source == source && _target == target) return _issue;
            _pending?.Cancel();
            _pending = null;
            (_reference, _source, _target) = (reference, source, target);
            if (source.IsUnresolved || target.IsUnresolved) return _issue = "资源约束不可用";
            if (target.AcceptsOutput(source) == ResourceCompatibility.Incompatible) return _issue = "资源约束不兼容";
            if (reference == null) return _issue = null;
            var facts = ResourceMetadata.Describe(reference);
            var a = source.Evaluate(facts);
            var b = target == source ? a : target.Evaluate(facts);
            if (a == ConstraintResult.Rejected || b == ConstraintResult.Rejected) return _issue = "资源不满足约束";
            if (a == ConstraintResult.Accepted && b == ConstraintResult.Accepted) return _issue = null;
            var lifetime = engine._resourceLifetime ??= new();
            _pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _issue = "正在检查资源…";
            _ = ProbeAsync(engine, source == target ? source : source.And(target), reference, _pending);
            return _issue;
        }

        async Task ProbeAsync(DriverEngine engine, ResourceConstraint constraint, ResourceReference reference, CancellationTokenSource request) {
            string? issue;
            try {
                issue = await constraint.CheckAsync(reference, engine._surface.Services, request.Token).ConfigureAwait(false) switch {
                    ConstraintResult.Accepted => null,
                    ConstraintResult.Rejected => "资源不满足约束",
                    _ => "缺少必要的资源信息"
                };
            } catch (OperationCanceledException) when (request.IsCancellationRequested) {
                request.Dispose();
                return;
            } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException) {
                issue = ex.Message;
            }
            Dispatcher.UIThread.Post(() => {
                request.Dispose();
                if (_pending != request || engine._disposed) return;
                _pending = null;
                _issue = issue;
                engine.Step(0);
            });
        }
    }

    sealed class Plan {
        internal static readonly Plan Empty = new();
        Plan() {
            _owner = null!;
            _engine = null!;
        }

        readonly Dictionary<Guid, StepNode> _nodes = [];
        readonly Dictionary<string, StackPlan> _targets = new(StringComparer.Ordinal);
        readonly List<DriverSlot>? _conditionalSlots;
        internal bool HasTargets => _targets.Count != 0;
        internal string? OutputIssue => _targets.GetValueOrDefault(SceneVariable.ValueTarget)?.Issue;
        readonly DriverEngine _engine;
        readonly IDrivable _owner;
        readonly long _structureVersion;
        long _version;
        bool _hasDynamicShape;
        internal bool Demanded { get; private set; }
        internal bool UsesVariables { get; private set; }
        internal bool HasContainers { get; private set; }
        bool _hovered;
        internal bool NeedsMore { get; private set; }
        internal bool Changed => _owner.Drivers.Version != _version;
        internal bool Pending { get; private set; }
        double _dt;

        sealed class StackPlan(DriverValueKind input, DriverValueKind output, StepNode[] steps) {
            internal readonly DriverValueKind InputKind = input, OutputKind = output;
            internal readonly StepNode[] Steps = steps;
            internal DriverSlot? Slot;
            internal ModelField? Parameter;
            internal DriverValue? Input;
            internal DriverValue Output;
            internal bool Requested, Active, Always, Invalid, Sampled;
            internal string? Issue;
        }

        sealed class StepNode(Plan plan, Driver driver, DriverRegistration? source) : IDriverInvocation {
            internal readonly Driver Driver = driver;
            internal readonly DriverRegistration? Source = source;
            internal IReadOnlyList<ModelField> Fields = [];
            internal Dictionary<string, StackPlan>? Stacks;
            internal bool HasParameters;
            internal DriverResult? Result;
            internal ResourceCheck? Check;
            internal ResourceConstraint? Consumer;
            internal bool Sampled;
            internal DriverSignature Signature;
            internal DriverInput Input;
            internal DriverValueKind Output;
            internal string? Error;
            internal bool Skip;
            public string? Issue { get; set; }

            public DriverValue Parameter(string id) {
                if (HasParameters && Stacks!.TryGetValue(id, out var stack) && stack.Parameter != null)
                    return stack.Output;
                for (int i = 0; i < Fields.Count; i++) {
                    var field = Fields[i];
                    if (field.Id == id) return field.ReadSignal(Driver);
                }
                throw new ArgumentException($"Unknown driver field '{id}' on '{Driver.SourceId}'.", nameof(id));
            }

            // Resolve before calling the source: a pending branch must not advance its state with a provisional value.
            internal void ResolveParameters() {
                foreach (var stack in Stacks!.Values) {
                    if (stack.Parameter is not { } definition) continue;
                    var value = Evaluate(stack, definition.ReadSignal(Driver));
                    if (plan.Pending || Issue != null) return;
                    if (value.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
                        stack.Output = value.Clamp(definition.Min, definition.Max);
                    else if (!definition.AcceptsSignal(value)) {
                        Issue = "参数值无效";
                        return;
                    }
                }
            }

            public DriverValue EvaluateStack(string id, DriverValue input) {
                if (Issue != null || plan.Pending) return input;
                if (Stacks == null || !Stacks.TryGetValue(id, out var stack) || stack.Parameter != null || input.Kind != stack.InputKind) {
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
            _structureVersion = owner.Drivers.StructureVersion;
            Demanded = previous?.Demanded == true;
            _version = owner.Drivers.Version;
            foreach (var (target, operations) in owner.Drivers) {
                var slot = slots?.GetValueOrDefault(target);
                var kind = owner is SceneVariable variable ? variable.Kind : slot?.Kind;
                if (kind == null) continue;
                if (slot?.Active != null) {
                    (_conditionalSlots ??= []).Add(slot);
                    if (!slot.Active(owner)) continue;
                }
                var stack = Compile(operations.Operations, kind.Value, kind.Value);
                stack.Slot = slot;
                _targets.Add(target, stack);
            }

            StackPlan Compile(IEnumerable<Driver> drivers, DriverValueKind input, DriverValueKind? output) {
                var kind = input;
                var steps = new List<StepNode>();
                foreach (var d in drivers) {
                    var descriptor = d is MissingDriver ? null : engine._registry.FindDriver(d.SourceId);
                    var node = new StepNode(this, d, descriptor);
                    var old = previous?._nodes.GetValueOrDefault(d.Id);
                    if (!ReferenceEquals(old?.Driver, d)) old = null;
                    _nodes.Add(d.Id, node);
                    steps.Add(node);
                    UsesVariables |= d is VariableDriver;
                    _hasDynamicShape |= descriptor?.Bypass != null || descriptor?.Resolve != null;
                    node.Skip = Skip(node);
                    if (node.Skip) continue;
                    if (d is VariableDriver wire) {
                        if (d.VariableId is not { } id || !engine._varById.TryGetValue(id, out var v) ||
                            wire.PortKind.HasValue != engine._ports.ContainsKey(id)) {
                            node.Error = wire.PortKind.HasValue ? "信号端口已缺失" : "变量已缺失";
                            continue;
                        }
                        if (wire.PortKind is { } expected && v.Kind != expected) {
                            node.Error = "端口类型已变化";
                            continue;
                        }
                        node.Output = v.Kind;
                    } else if (descriptor != null) {
                        if (owner is SceneVariable global && descriptor.Scope == DriverSourceScope.Host &&
                            engine._ports.GetValueOrDefault(global.Id)?.HostId == null) {
                            node.Error = "变量不能使用宿主操作";
                            continue;
                        }
                        var signature = node.Signature = descriptor.Signature(d);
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
                            stack.Always = child.AlwaysEvaluate;
                            stack.Active = stack.Always || old?.Stacks?.GetValueOrDefault(child.Id)?.Active == true;
                            (node.Stacks ??= new(StringComparer.Ordinal)).Add(child.Id, stack);
                        }
                        if (node.Error != null) continue;
                        node.Fields = d.GetFields();
                        foreach (var parameter in node.Fields) {
                            if (!parameter.Drivable || parameter.SignalKind is not { } paramKind) continue;
                            var list = d.Stack(parameter.Id);
                            if (list.Count == 0) continue;
                            _hasDynamicShape |= parameter.Active != null;
                            if (parameter.Active?.Invoke(d) == false) continue;
                            var stack = Compile(list, paramKind, paramKind);
                            stack.Always = stack.Active = true;
                            stack.Parameter = parameter;
                            (node.Stacks ??= new(StringComparer.Ordinal)).Add(parameter.Id, stack);
                            node.HasParameters = true;
                        }
                        HasContainers |= node.Stacks != null;
                    } else {
                        node.Error = "操作已缺失";
                        continue;
                    }
                    kind = node.Output;
                }
                // A resource conversion can deliberately change shape (collection -> file).
                // Validate the intermediate value against its consumer, not the final property.
                ResourceConstraint? consumer = null;
                for (int i = steps.Count - 1; i >= 0; i--) {
                    var step = steps[i];
                    if (step.Skip) continue;
                    step.Consumer = consumer;
                    consumer = step.Source?.InputConstraint;
                }
                return new(input, output ?? kind, steps.ToArray()) { Invalid = output != null && kind != output };
            }
        }

        bool Skip(StepNode node) => !node.Driver.IsEnabled || node.Source?.Bypass?.Invoke(node.Driver) == true ||
            node.Source?.LiveOnly == true && _engine._surface.Session.IsPreview;

        // Owner edits do not advance the driver collection's version.
        internal bool TargetsChanged() {
            if (_conditionalSlots != null)
                foreach (var slot in _conditionalSlots)
                    if (slot.Active!(_owner) != _targets.ContainsKey(slot.Id)) return true;
            return false;
        }

        // A plugin's signature, bypass or field activity can depend on ordinary values.
        // Snapshot only the parts that affect compilation; field values are always read live.
        internal bool RequiresCompilation() {
            if (this == Empty || _structureVersion != _owner.Drivers.StructureVersion) return true;
            if (_version == _owner.Drivers.Version) return false;
            if (_hasDynamicShape) {
                foreach (var node in _nodes.Values) {
                    if (node.Skip != Skip(node)) return true;
                    if (node.Skip) continue;
                    if (node.Source?.Resolve != null && node.Source.Signature(node.Driver) != node.Signature)
                        return true;
                    for (int i = 0; i < node.Fields.Count; i++) {
                        var field = node.Fields[i];
                        if (!field.Drivable || field.Active == null || node.Driver.Stack(field.Id).Count == 0) continue;
                        if (field.Active(node.Driver) != (node.Stacks?.ContainsKey(field.Id) == true)) return true;
                    }
                }
            }
            _version = _owner.Drivers.Version;
            return false;
        }

        internal void Mark(Action<Driver> visit) {
            Demanded = true;
            foreach (var (target, stack) in _targets) {
                if (_engine.IsBypassed(_owner, target)) Clear(stack);
                else MarkStack(stack);
            }
            void MarkStack(StackPlan stack) {
                if (stack.Invalid) return;
                foreach (var node in stack.Steps) {
                    if (node.Skip || node.Error != null) continue;
                    visit(node.Driver);
                    if (node.Stacks != null)
                        foreach (var child in node.Stacks.Values)
                            if (child.Active) MarkStack(child);
                }
            }
        }

        internal bool TryRead(Guid id, string? branch, out DriverResult result) {
            result = default;
            if (Pending || !_nodes.TryGetValue(id, out var node) || !node.Sampled || node.Result is not { } last) return false;
            if (branch == null) {
                result = last;
                return true;
            }
            if (node.Stacks == null || !node.Stacks.TryGetValue(branch, out var stack) ||
                !stack.Sampled || stack.Input is not { } input) return false;
            result = new(input, stack.Output, stack.Issue);
            return true;
        }

        internal bool Run(bool hovered, double dt) {
            Pending = false;
            _hovered = hovered;
            _dt = dt;
            NeedsMore = false;
            bool changed = false;
            foreach (var (target, stack) in _targets) {
                if (_engine.IsBypassed(_owner, target)) continue;
                var basis = _owner is SceneVariable v ? _engine.ResolveVariableBase(v) : stack.Slot?.ReadBase?.Invoke(_owner) ?? stack.Input;
                if (basis is not { } input) continue;
                var result = Execute(stack, input);
                if (Pending) break;
                changed |= stack.Input == null || stack.Output != result;
                stack.Input = input;
                stack.Output = result;
            }
            return changed;
        }

        internal DriverValue Get(string target, DriverValue basis, bool hovered = false) {
            if (!_targets.TryGetValue(target, out var stack) || _engine.IsBypassed(_owner, target)) return basis;
            if (_engine._surface.IsPaused) return stack.Input.HasValue ? stack.Output : basis;
            if (stack.Input != basis) {
                _hovered = hovered;
                _dt = 0;
                var output = Execute(stack, basis);
                stack.Input = basis;
                stack.Output = Pending ? basis : output;
                if (NeedsMore || _engine._branchesChanged) _engine.EnsureTicking();
            }
            return stack.Output;
        }

        internal void Reset() {
            Demanded = false;
            Pending = false;
            foreach (var stack in _targets.Values) Clear(stack);
        }

        static void Clear(StackPlan stack) {
            stack.Input = null;
            stack.Sampled = stack.Requested = false;
            foreach (var node in stack.Steps) {
                node.Sampled = false;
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
                if (node.Skip) continue;
                node.Issue = node.Error;
                var output = current;
                if (stack.Invalid) node.Issue ??= "栈输出类型不匹配";
                else if (!node.Input.Accepts(current.Kind))
                    node.Issue ??= "输入类型不匹配";
                else if (node.Source?.InputConstraint is { } required && (current.Constraint == null ||
                    required.AcceptsOutput(current.Constraint) == ResourceCompatibility.Incompatible || !required.MayAccept(current.AsResource())))
                    node.Issue ??= $"需要{required.Name}输入";
                if (node.HasParameters && node.Issue == null) node.ResolveParameters();
                if (node.Issue == null && !Pending) {
                    if (d is VariableDriver && d.VariableId is { } id) {
                        if (_engine._pendingVars.Contains(id)) Pending = true;
                        else if (_engine._portIssues.TryGetValue(id, out var fault)) node.Issue = fault;
                        else if (!_engine._demandedVars.Contains(id) || !_engine._varValues.TryGetValue(id, out output))
                            node.Issue = d is VariableDriver { PortKind: not null } ? "信号宿主已休眠或未挂载" : "变量不可用";
                    } else if (node.Source is { } source) {
                        var runtime = _engine.Runtime(d, source, _dt, out var delta);
                        var context = new DriverSampleContext(node, _owner, d, node.Input.ReadsInput ? current : null,
                            runtime.Previous is { } last && last.Kind == node.Output ? last : null,
                            delta, _hovered, _engine._surface.NormalizedPointer, node.Consumer ?? input.Constraint);
                        output = runtime.Instance.Sample(context, out var more);
                        if (!Pending)
                            runtime.Previous = node.Issue == null && output.Kind == node.Output ? output : null;
                        NeedsMore |= more;
                    } else node.Issue = "操作未激活";
                    if (output.Kind != node.Output) node.Issue ??= "输出类型不匹配";
                    else if (!Pending && node.Issue == null && output.Kind == DriverValueKind.Resource) {
                        var sourceRule = node.Source?.OutputConstraint ?? output.Constraint;
                        var targetRule = node.Consumer ?? input.Constraint ?? sourceRule;
                        if (sourceRule == null || targetRule == null) node.Issue = "缺少资源约束";
                        else {
                            if (sourceRule.IsUnresolved) sourceRule = _engine._registry.FindConstraint(sourceRule.Id) ?? sourceRule;
                            if (targetRule.IsUnresolved) targetRule = _engine._registry.FindConstraint(targetRule.Id) ?? targetRule;
                            node.Issue = (node.Check ??= new()).Check(_engine, sourceRule, targetRule, output.AsResource());
                            if (node.Issue == null) output = DriverValue.FromResource(node.Consumer != null ? sourceRule : targetRule, output.AsResource());
                        }
                    }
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
            if (current.Kind == stack.OutputKind && (input.Constraint == null || current.Constraint == input.Constraint)) return current;
            stack.Issue ??= "栈输出类型不匹配";
            return input;
        }
    }
}
