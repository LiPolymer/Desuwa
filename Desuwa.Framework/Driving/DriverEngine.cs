using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

public interface IDriverValues {
    IDrivable? Model => null;
    bool HasDrivers { get; }
    bool Suspended { get; set; }
    double GetNumber(string slotId, double baseValue);
    Vector GetVector(string slotId, Vector baseValue);
    bool GetBool(string slotId, bool baseValue);
    Color GetColor(string slotId, Color baseValue);
    string GetString(string slotId, string baseValue);
    DriverValue GetResource(string slotId, DriverValue basis);
}

internal interface IPreviewPointerTarget {
    Visual Layer { get; }
    void SetPreviewPointerOver(bool over);
}

internal static class DriverGraph {
    internal static void ValidateAcyclic(IEnumerable<SceneVariable> variables) {
        if (variables.Any())
            TopologicalOrder(variables);
    }

    internal static bool WouldCreateCycle(IEnumerable<SceneVariable> variables, Guid fromVariableId, Guid candidateTargetId) {
        if (fromVariableId == candidateTargetId)
            return true;
        var map = new Dictionary<Guid, SceneVariable>();
        foreach (var v in variables)
            map[v.Id] = v;
        if (!map.ContainsKey(candidateTargetId))
            return false;

        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(candidateTargetId);
        while (stack.Count > 0) {
            var current = stack.Pop();
            if (current == fromVariableId)
                return true;
            if (!visited.Add(current) || !map.TryGetValue(current, out var variable))
                continue;
            foreach (var driver in DriverTree.Walk(variable.Drivers)) {
                if (driver is VariableDriver && driver.VariableId is { } dep)
                    stack.Push(dep);
            }
        }
        return false;
    }

    internal static List<SceneVariable> TopologicalOrder(IEnumerable<SceneVariable> variables) {
        var map = new Dictionary<Guid, SceneVariable>();
        foreach (var v in variables)
            map[v.Id] = v;

        var inDegree = new Dictionary<Guid, int>(map.Count);
        var dependents = new Dictionary<Guid, List<Guid>>(map.Count);
        foreach (var id in map.Keys) {
            inDegree[id] = 0;
            dependents[id] = [];
        }

        foreach (var v in map.Values) {
            var seen = new HashSet<Guid>();
            foreach (var driver in DriverTree.Walk(v.Drivers)) {
                if (driver is not VariableDriver || driver.VariableId is not { } dep)
                    continue;
                if (!map.ContainsKey(dep) || !seen.Add(dep))
                    continue;
                inDegree[v.Id]++;
                dependents[dep].Add(v.Id);
            }
        }

        var queue = new Queue<Guid>();
        foreach (var (id, deg) in inDegree) {
            if (deg == 0)
                queue.Enqueue(id);
        }

        var ordered = new List<SceneVariable>(map.Count);
        while (queue.Count > 0) {
            var id = queue.Dequeue();
            ordered.Add(map[id]);
            foreach (var next in dependents[id]) {
                if (--inDegree[next] == 0)
                    queue.Enqueue(next);
            }
        }
        if (ordered.Count != map.Count)
            throw new JsonException("Cycle detected in scene variables.");
        return ordered;
    }
}

/// <summary>
/// One variable scope on a surface, with its own DAG, demanded sources and bindings.
/// </summary>
internal sealed partial class DriverEngine : IDisposable {
    readonly SceneSurface _surface;
    IReadOnlyList<SceneVariable> _variables;
    readonly SceneDocument? _document;
    BlockBoard _board = BlockBoard.Empty;
    readonly Dictionary<Guid, SignalNode> _ports = [];
    readonly Dictionary<Guid, string> _portIssues = [];
    readonly VariableCollection? _sceneVariables;
    Dictionary<Modifier, DriverEngine>? _memberScopes;
    Action? _refreshInputs;
    internal bool Demands(Guid id) => _demandedVars.Contains(id);
    readonly PluginRegistry _registry;
    readonly Dictionary<Driver, SourceState> _sources = new(ReferenceEqualityComparer.Instance);
    readonly List<Binding> _bindings = [];
    readonly Dictionary<Guid, int> _watchedVariables = [];

    readonly Dictionary<IDrivable, HashSet<string>> _bypassed = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<Guid> _bypassedOverrides = [];
    readonly Dictionary<Guid, SceneVariable> _varById = [];
    readonly Dictionary<Guid, DriverValue> _varValues = [];
    readonly HashSet<Guid> _demandedVars = [];
    readonly HashSet<Guid> _pendingVars = [];
    readonly HashSet<Driver> _wantedSources = new(ReferenceEqualityComparer.Instance);
    readonly Action<Driver> _markDriver;
    long _frame;
    Dictionary<SceneVariable, Plan> _varPlans = [];
    List<SceneVariable> _varOrder = [];

    bool _branchesChanged;
    bool _hasPointer;
    bool _ticking;
    bool _pointerSubscribed;
    bool _disposed;

    internal bool NeedsPointer => !_disposed && _hasPointer;

    internal DriverEngine(SceneSurface surface, IReadOnlyList<SceneVariable>? locals = null) {
        _surface = surface;
        _registry = surface.Session.Registry;
        _markDriver = MarkDriver;

        if (locals == null) {
            _document = surface.Document;
            _document.PropertyChanged += BoardChanged;
            _sceneVariables = surface.Document.Variables;
            _surface.Session.VariableOverrides.Changed += OnVariableOverridesChanged;
        }
        _variables = locals ?? _sceneVariables!;
        if (_variables is VariableCollection mutable)
            mutable.CollectionChanged += OnVariablesCollectionChanged;
        if (_document != null) ReadBoard();
        foreach (var variable in _variables)
            Observe(variable);
        surface.PausedChanged += OnPausedChanged;
        RebuildGraph();
    }

    // Owned properties (e.g. brush stops) bind through ElementContext, not ModifierContext.
    // Resolve by the expanded model's identity, never the shared definition's IDs.
    internal void RegisterMembers(IReadOnlyList<Modifier> members, DriverEngine scope) {
        _memberScopes ??= new(ReferenceEqualityComparer.Instance);
        foreach (var member in members) _memberScopes.Add(member, scope);
    }

    internal void UnregisterMembers(IReadOnlyList<Modifier> members) {
        foreach (var member in members) _memberScopes!.Remove(member);
    }

    internal IDriverValues Bind(
        IDrivable model,
        IReadOnlyDictionary<string, DriverSlot>? slots,
        ElementContext owner,
        Visual? hoverLayer,
        Action<IDriverValues> apply,
        out IDisposable handle,
        bool isHostOwnedBorder = false,
        DriverEngine? inputScope = null) {
        if (_memberScopes != null && model is ModelNode node) {
            while (node.ParentNode is { } parent) node = parent;
            if (node is Modifier member && _memberScopes.TryGetValue(member, out var scope))
                return scope.Bind(model, slots, owner, hoverLayer, apply, out handle, isHostOwnedBorder, inputScope);
        }
        var binding = new Binding(this, model, slots, owner, hoverLayer, apply, isHostOwnedBorder);
        _bindings.Add(binding);
        try {
            RefreshBinding(binding);
        } catch {
            binding.Dispose();
            throw;
        }
        if (inputScope != null) inputScope._refreshInputs = binding.RefreshTargets;
        handle = binding;
        return binding;
    }

    internal event Action? VariablesSampled;
    bool _samplingBindings;

    // A driven template can switch dependencies during Apply. Finish the current
    // pass before sampling the new graph; never recursively tick other bindings.
    void WatchChanged() {
        if (_samplingBindings) {
            _branchesChanged = true;
            return;
        }
        RefreshDemand();
        Step(0);
    }

    internal IDisposable WatchVariables(IEnumerable<Guid> ids) {
        var list = ids.ToArray();
        foreach (var id in list)
            _watchedVariables[id] = _watchedVariables.GetValueOrDefault(id) + 1;
        WatchChanged();
        return new ActionDisposable(() => {
            if (_disposed)
                return;
            foreach (var id in list) {
                if (_watchedVariables.TryGetValue(id, out var count)) {
                    if (count <= 1)
                        _watchedVariables.Remove(id);
                    else
                        _watchedVariables[id] = count - 1;
                }
            }
            WatchChanged();
        });
    }

    internal bool TryGetVariableValue(Guid id, out DriverValue value) {
        if (!_surface.IsPaused && _demandedVars.Contains(id) && !_pendingVars.Contains(id) && _varValues.TryGetValue(id, out value))
            return true;
        if (_varById.TryGetValue(id, out var variable)) {
            value = ClampVariable(variable, ResolveVariableBase(variable));
            return true;
        }
        value = default;
        return false;
    }

    internal bool TryGetDriverResult(IDrivable model, Guid id, out DriverResult result, string? branch = null) {
        result = default;
        if (_disposed || _surface.IsPaused)
            return false;
        if (model is SceneVariable variable)
            return _demandedVars.Contains(variable.Id) && _varPlans.TryGetValue(variable, out var plan) && plan.TryRead(id, branch, out result);
        foreach (var binding in _bindings)
            if (ReferenceEquals(binding.Model, model) && !binding.IsPausedOrSuspended && binding.Plan.TryRead(id, branch, out result))
                return true;
        return false;
    }

    bool IsBypassed(IDrivable model, string target) =>
        _bypassed.TryGetValue(model, out var slots) && slots.Contains(target);

    internal void SetDriverBypass(IDrivable model, string slotId, bool bypass) {
        if (_disposed)
            return;
        if (bypass) {
            if (!_bypassed.TryGetValue(model, out var slots))
                _bypassed.Add(model, slots = new(StringComparer.Ordinal));
            if (!slots.Add(slotId))
                return;
        } else {
            if (!_bypassed.TryGetValue(model, out var slots) || !slots.Remove(slotId))
                return;
            if (slots.Count == 0)
                _bypassed.Remove(model);
        }
        foreach (var binding in _bindings) {
            if (ReferenceEquals(binding.Model, model))
                binding.UpdateEnabledDrivers();
        }
        RefreshDemand();
        Step(0, forceModel: model);
    }

    internal bool WouldCreateCycle(Guid fromVariableId, Guid candidateTargetId) =>
        DriverGraph.WouldCreateCycle(_variables, fromVariableId, candidateTargetId);

    void Observe(SceneVariable variable) {
        variable.PropertyChanged += OnVariablePropertyChanged;
        variable.Drivers.Changed += OnVariableDriversChanged;
    }

    void Unobserve(SceneVariable variable) {
        variable.PropertyChanged -= OnVariablePropertyChanged;
        variable.Drivers.Changed -= OnVariableDriversChanged;
    }

    void ReadBoard() {
        _board = _document!.Board;
        _ports.Clear();
        foreach (var node in _board.Nodes)
            foreach (var output in node.Outputs) _ports.Add(output.Id, node);
        _variables = _ports.Count == 0 ? _document.Variables : [.. _document.Variables, .. _board.Outputs];
        UpdateHosts();
    }

    void BoardChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName != nameof(SceneDocument.Board) || _disposed) return;
        if (_board.Nodes == _document!.Board.Nodes) return;
        foreach (var output in _board.Outputs) Unobserve(output);
        ReadBoard();
        foreach (var output in _board.Outputs) Observe(output);
        RebuildGraph(typesChanged: true);
        RefreshDemand();
        Step(0);
    }

    void OnVariablesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        if (_ports.Count > 0) _variables = [.. _document!.Variables, .. _board.Outputs];
        if (e.Action == NotifyCollectionChangedAction.Reset) {
            foreach (var v in _varById.Values) Unobserve(v);
            foreach (var v in _variables) Observe(v);
        } else {
            if (e.OldItems != null)
                foreach (SceneVariable old in e.OldItems) Unobserve(old);
            if (e.NewItems != null)
                foreach (SceneVariable added in e.NewItems) Observe(added);
        }
        RebuildGraph(typesChanged: true);
        RefreshDemand();
        Step(0);
    }

    void OnVariableDriversChanged() {
        foreach (var plan in _varPlans.Values) {
            if (!plan.Changed) continue;
            if (plan.RequiresCompilation()) {
                RebuildGraph();
                RefreshDemand();
            } else if (!plan.Demanded) continue;
            Step(0);
            return;
        }
    }

    internal DriverValue ResolveVariableBase(SceneVariable variable) {
        if (_sceneVariables != null && !_bypassedOverrides.Contains(variable.Id) &&
            variable.IsExposed &&
            _surface.Session.VariableOverrides.TryGetSignal(variable.Id, out var overrideValue) &&
            overrideValue.SameType(variable.Value))
            return overrideValue;
        return variable.Value;
    }

    internal bool IsVariableOverrideBypassed(Guid id) => _bypassedOverrides.Contains(id);

    internal void SetVariableOverrideBypass(Guid id, bool bypass) {
        if (_disposed)
            return;
        bool changed = bypass ? _bypassedOverrides.Add(id) : _bypassedOverrides.Remove(id);
        if (!changed)
            return;
        if (_demandedVars.Contains(id))
            Step(0);
    }

    void OnVariableOverridesChanged(Guid? id) {
        if (_disposed || _surface.IsPaused)
            return;
        if (id == null || _demandedVars.Contains(id.Value))
            Step(0);
    }

    void OnVariablePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(SceneVariable.Kind)) {
            RebuildGraph(typesChanged: true);
            RefreshDemand();
        } else if (e.PropertyName is nameof(SceneVariable.Name) or nameof(SceneVariable.Unit) ||
                   sender is not SceneVariable variable || !_demandedVars.Contains(variable.Id)) {
            return;
        }
        Step(0);
    }

    void OnPausedChanged(bool _) {
        if (_disposed)
            return;
        RefreshDemand();
        if (!_surface.IsPaused)
            Step(0);
    }

    void OnPointerChanged() {
        if (_disposed || !_hasPointer)
            return;
        Step(0);
    }

    void OnSourceWoke() {
        if (_disposed || _surface.IsPaused)
            return;
        EnsureTicking();
    }

    void OnFrameTick(TimeSpan delta) {
        if (_disposed || _surface.IsPaused) {
            StopTicking();
            return;
        }
        Step(delta.TotalSeconds);
    }

    void RebuildGraph(bool typesChanged = false) {
        _varById.Clear();
        _varValues.Clear();
        var plans = new Dictionary<SceneVariable, Plan>(_variables.Count);
        foreach (var variable in _variables)
            _varById[variable.Id] = variable;
        foreach (var variable in _variables) {
            var previous = _varPlans.GetValueOrDefault(variable);
            plans.Add(variable, !typesChanged && previous != null && !previous.RequiresCompilation()
                ? previous : new Plan(this, variable, null, previous));
        }
        if (typesChanged)
            foreach (var binding in _bindings)
                if (binding.UsesVariables) binding.SyncDrivers();
        _varPlans = plans;
        _varOrder = DriverGraph.TopologicalOrder(_variables);
    }

    void MarkDriver(Driver driver) {
        if (driver is VariableDriver && driver.VariableId is { } dep) {
            _demandedVars.Add(dep);
            return;
        }
        if (!_wantedSources.Add(driver)) return;
        if (!_surface.IsPaused && _registry.FindDriver(driver.SourceId)?.Activity.HasFlag(PresentationActivity.Pointer) == true)
            _hasPointer = true;
    }

    void RefreshDemand() {
        if (_disposed)
            return;
        _demandedVars.Clear();
        _wantedSources.Clear();
        foreach (var host in _hosts.Values) host.Needed = false;
        bool hadPointer = _hasPointer;
        _hasPointer = false;

        // Logical demand survives a surface pause. Keep the state, not its subscriptions.
        foreach (var id in _watchedVariables.Keys)
            _demandedVars.Add(id);
        foreach (var binding in _bindings) {
            if (!binding.HasDrivers) continue;
            if (binding.DemandsDrivers) binding.Plan.Mark(_markDriver);
            else binding.Plan.Reset();
        }
        // The reverse topological pass discovers each dependency before its turn.
        for (int i = _varOrder.Count - 1; i >= 0; i--) {
            var variable = _varOrder[i];
            var plan = _varPlans[variable];
            if (_demandedVars.Contains(variable.Id) && Available(variable.Id)) {
                if (_ports.TryGetValue(variable.Id, out var port) && port.HostId is { } host && _hosts.TryGetValue(host, out var observer))
                    observer.Needed = true;
                plan.Mark(_markDriver);
            } else if (plan.Demanded) {
                _varValues.Remove(variable.Id);
                plan.Reset();
            }
        }

        foreach (var host in _hosts.Values) host.Observe(host.Needed && !_surface.IsPaused);
        foreach (var (driver, state) in _sources) {
            if (!_wantedSources.Contains(driver) || !ReferenceEquals(driver.Parent, state.Parent)) {
                _sources.Remove(driver);
                state.Dispose();
            } else if (_surface.IsPaused) state.SetActive(false);
        }

        if (_hasPointer && !_pointerSubscribed) {
            _pointerSubscribed = true;
            _surface.PointerChanged += OnPointerChanged;
        } else if (!_hasPointer && _pointerSubscribed) {
            _pointerSubscribed = false;
            _surface.PointerChanged -= OnPointerChanged;
        }
        if (hadPointer != _hasPointer)
            _surface.NotifyPointerPreviewRequirementChanged();

        if (_surface.IsPaused || _wantedSources.Count == 0)
            StopTicking();
        _refreshInputs?.Invoke();
    }

    // Prepare only operations that are actually sampled. A branch switch can take several
    // passes, and several bindings can consume the same operation in a single frame.
    SourceState Runtime(Driver driver, DriverRegistration registration, double dt, out double delta) {
        if (!_sources.TryGetValue(driver, out var state)) {
            var context = new DriverContext(_surface);
            IDriverRuntime runtime;
            try {
                runtime = registration.CreateRuntime(driver, context);
            } catch {
                try {
                    context.Cancel();
                } finally {
                    context.Dispose();
                }
                throw;
            }
            state = new SourceState(this, driver.Parent!, context, runtime);
            _sources.Add(driver, state);
        }
        delta = state.Prepare(_frame, dt);
        return state;
    }

    // Mount and resume sample only this binding, without stopping another binding's clock.
    void RefreshBinding(Binding binding, bool demandChanged = true) {
        if (!binding.HasDrivers) {
            binding.InvokeApply();
            return;
        }
        if (demandChanged)
            RefreshDemand();
        if (_surface.IsPaused || binding.IsPausedOrSuspended)
            return;
        _frame++;
        bool needsMore = binding.UsesVariables && EvaluateVariables(0);
        needsMore |= EvaluateBinding(binding, 0, forceApply: demandChanged);
        if (_branchesChanged)
            Step(0);
        else if (needsMore)
            EnsureTicking();
    }

    void Step(double dtSeconds, IDrivable? forceModel = null) {
        if (_disposed || _surface.IsPaused)
            return;
        bool needsMore;
        // A plugin may change its choice on every call. Bound synchronous work even in that case.
        int passes = 0;
        _frame++;
        // Resolve newly requested child stacks before returning to the UI. Never advance time twice.
        do {
            if (_branchesChanged) {
                _branchesChanged = false;
                foreach (var binding in _bindings)
                    if (binding.Plan.HasContainers) binding.UpdateEnabledDrivers();
                RefreshDemand();
            }
            needsMore = EvaluateVariables(dtSeconds);
            _samplingBindings = true;
            try {
                for (int i = 0; i < _bindings.Count; i++) {
                    var binding = _bindings[i];
                    needsMore |= EvaluateBinding(binding, dtSeconds, forceApply: ReferenceEquals(binding.Model, forceModel));
                }
            } finally {
                _samplingBindings = false;
            }
        } while (_branchesChanged && ++passes <= DriverTree.MaxDepth + _varOrder.Count);
        VariablesSampled?.Invoke();
        if (needsMore || _branchesChanged)
            EnsureTicking();
        else
            StopTicking();
    }

    static DriverValue ClampVariable(SceneVariable variable, DriverValue current) =>
        variable.Clamp ? current.Clamp(variable.Min, variable.Max) : current;

    bool EvaluateVariables(double dtSeconds) {
        _pendingVars.Clear();
        _portIssues.Clear();
        if (_demandedVars.Count == 0)
            return false;
        bool needsMore = false;
        foreach (var variable in _varOrder) {
            if (!_demandedVars.Contains(variable.Id))
                continue;
            var plan = _varPlans[variable];
            if (!plan.Demanded) continue;
            bool hovered = _ports.TryGetValue(variable.Id, out var port) && port.HostId is { } id && _hosts[id].Hovered;
            plan.Run(hovered, dtSeconds);
            needsMore |= plan.NeedsMore;
            if (plan.Pending) _pendingVars.Add(variable.Id);
            else if (port != null && plan.OutputIssue is { } issue) {
                _varValues.Remove(variable.Id);
                _portIssues[variable.Id] = issue;
            }
            else _varValues[variable.Id] = ClampVariable(variable, plan.Get(SceneVariable.ValueTarget, ResolveVariableBase(variable)));
        }
        return needsMore;
    }

    bool EvaluateBinding(Binding binding, double dtSeconds, bool forceApply) {
        if (binding.IsPausedOrSuspended || (!binding.HasDrivers && !forceApply))
            return false;

        bool changed = binding.Plan.Run(binding.IsEffectivelyHovered, dtSeconds);
        if (binding.Plan.Pending) {
            binding.PendingApply = true;
            return binding.Plan.NeedsMore;
        }
        if (changed || forceApply || binding.PendingApply) {
            binding.PendingApply = false;
            binding.InvokeApply();
            binding.Owner.InvalidatePresentation();
        }
        return binding.Plan.NeedsMore;
    }

    void RemoveBinding(Binding binding) {
        _bindings.Remove(binding);
        if (!_disposed && binding.HasDrivers)
            RefreshDemand();
    }

    void EnsureTicking() {
        if (_ticking || _disposed || _surface.IsPaused)
            return;
        _ticking = true;
        _surface.FrameTick += OnFrameTick;
    }

    void StopTicking() {
        if (!_ticking)
            return;
        _ticking = false;
        _surface.FrameTick -= OnFrameTick;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _resourceLifetime?.Cancel();
        _resourceLifetime?.Dispose();
        _refreshInputs = null;
        StopTicking();
        if (_pointerSubscribed) {
            _pointerSubscribed = false;
            _surface.PointerChanged -= OnPointerChanged;
        }
        _surface.PausedChanged -= OnPausedChanged;
        _surface.ChildrenChanged -= HostsChanged;
        foreach (var observer in _hosts.Values) observer.Dispose();
        _hosts.Clear();
        if (_sceneVariables != null)
            _surface.Session.VariableOverrides.Changed -= OnVariableOverridesChanged;
        if (_document != null) _document.PropertyChanged -= BoardChanged;
        if ((_sceneVariables ?? _variables) is VariableCollection mutable)
            mutable.CollectionChanged -= OnVariablesCollectionChanged;
        foreach (var v in _variables)
            Unobserve(v);
        foreach (var binding in _bindings.ToArray())
            binding.Dispose();
        _bindings.Clear();
        foreach (var state in _sources.Values)
            state.Dispose();
        _sources.Clear();
    }

    sealed class SourceState(DriverEngine engine, DriverStack parent, DriverContext context, IDriverRuntime instance) : IDisposable {
        internal DriverStack Parent { get; } = parent;
        internal IDriverRuntime Instance { get; } = instance;
        internal DriverValue? Previous;
        TimeSpan _elapsed;
        bool _active;
        long _prepared = -1;

        internal double Prepare(long frame, double dt) {
            if (_prepared == frame) return 0;
            _prepared = frame;
            if (!_active) {
                SetActive(true);
                dt = 0;
            }
            _elapsed += TimeSpan.FromSeconds(dt);
            Instance.PrepareFrame(_elapsed, dt);
            return dt;
        }

        internal void SetActive(bool active) {
            if (_active == active) return;
            _active = active;
            if (active) Instance.Woke += engine.OnSourceWoke;
            else Instance.Woke -= engine.OnSourceWoke;
            Instance.SetActive(active);
        }

        public void Dispose() {
            try {
                SetActive(false);
            } finally {
                try {
                    context.Cancel();
                } finally {
                    try {
                        Instance.Dispose();
                    } finally {
                        context.Dispose();
                    }
                }
            }
        }
    }

    sealed class Binding : IDriverValues, IPreviewPointerTarget, IDisposable {
        readonly DriverEngine _engine;
        readonly IReadOnlyDictionary<string, DriverSlot>? _slots;
        readonly Action<IDriverValues> _apply;
        Action<Driver>? _markHover;
        long _version;
        readonly bool _isHostOwnedBorder;

        bool _suspended;
        bool _hasHover;
        bool _hoverObserved;
        bool _ownedTransparentBg;
        bool _previewHovered;
        bool _applying;

        public IDrivable Model { get; }
        internal ElementContext Owner { get; }
        internal Visual? HoverLayer { get; }
        internal Plan Plan { get; private set; } = null!;
        internal bool Disposed { get; private set; }

        public bool HasDrivers { get; private set; }
        internal bool PendingApply { get; set; }
        internal bool UsesVariables { get; private set; }
        public Visual Layer => HoverLayer ?? Owner.Host;
        internal bool IsPausedOrSuspended => Disposed || _suspended || Owner.IsPaused;
        // Surface.PausedChanged reaches the engine before the context hierarchy.
        internal bool DemandsDrivers {
            get {
                if (Disposed || _suspended) return false;
                if (!Owner.IsPaused) return true;
                for (ElementContext? current = Owner; current != null; current = current.Parent)
                    if (!current.Element.IsEnabled) return false;
                return true;
            }
        }
        internal bool IsEffectivelyHovered => _hasHover && (_previewHovered || (HoverLayer ?? Owner.Host) is InputElement { IsPointerOver: true });

        public bool Suspended {
            get => _suspended;
            set {
                if (_suspended == value || Disposed)
                    return;
                _suspended = value;
                UpdateHoverSubscription(_hasHover && !IsPausedOrSuspended);
                _engine.RefreshBinding(this);
            }
        }

        internal Binding(
            DriverEngine engine,
            IDrivable model,
            IReadOnlyDictionary<string, DriverSlot>? slots,
            ElementContext owner,
            Visual? hoverLayer,
            Action<IDriverValues> apply,
            bool isHostOwnedBorder) {
            _engine = engine;
            Model = model;
            _slots = slots;
            Owner = owner;
            HoverLayer = hoverLayer;
            _apply = apply;
            _isHostOwnedBorder = isHostOwnedBorder;

            if (model is INotifyPropertyChanged notify)
                notify.PropertyChanged += OnModelChanged;
            Model.Drivers.Changed += OnDriversChanged;
            owner.PausedChanged += OnOwnerPausedChanged;
            SyncDrivers();
        }

        void OnOwnerPausedChanged(bool paused) {
            if (Disposed)
                return;
            UpdateHoverSubscription(_hasHover && !IsPausedOrSuspended);
            if (HasDrivers)
                _engine.RefreshBinding(this);
            else if (!paused && !_suspended)
                InvokeApply();
        }

        // The local DAG decides which exposed inputs need the parent scope's drivers.
        internal void RefreshTargets() {
            if (Disposed || !Plan.TargetsChanged()) return;
            SyncDrivers();
            _engine.RefreshDemand();
            _engine.RefreshBinding(this, demandChanged: false);
        }

        void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
            if (Disposed || _applying) return;
            if (Plan.TargetsChanged()) {
                // Release inactive sources across all bindings before any consumer reads the new values.
                foreach (var binding in _engine._bindings)
                    if (ReferenceEquals(binding.Model, Model) && (binding == this || binding.Plan.TargetsChanged()))
                        binding.SyncDrivers();
                _engine.RefreshDemand();
                _engine.Step(0, forceModel: Model);
            } else if (HasDrivers)
                _engine.RefreshBinding(this, demandChanged: false);
        }

        void OnDriversChanged() {
            if (Disposed || _version == Model.Drivers.Version) return;
            bool structural = false;
            // A plugin may bind multiple properties to the same model. Update all
            // stacks before any apply callback observes the new driver list.
            foreach (var binding in _engine._bindings) {
                if (!ReferenceEquals(binding.Model, Model)) continue;
                if (binding.Plan.RequiresCompilation()) {
                    binding.SyncDrivers();
                    structural = true;
                } else binding._version = Model.Drivers.Version;
            }
            if (structural) _engine.RefreshDemand();
            _engine.Step(0, forceModel: Model);
        }

        void OnHoverLayerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change) {
            if (Disposed || !_hasHover || _suspended || change.Property != InputElement.IsPointerOverProperty)
                return;
            _engine.RefreshBinding(this, demandChanged: false);
        }

        public void SetPreviewPointerOver(bool over) {
            if (Disposed || _previewHovered == over)
                return;
            _previewHovered = over;
            if (_hasHover && !_suspended)
                _engine.RefreshBinding(this, demandChanged: false);
        }

        internal void SyncDrivers() {
            _version = Model.Drivers.Version;
            Plan = Model.Drivers.Count == 0 ? Plan.Empty : new Plan(_engine, Model, _slots, Plan);
            UpdateEnabledDrivers();
        }

        internal void UpdateEnabledDrivers() {
            HasDrivers = Plan.HasTargets;
            UsesVariables = Plan.UsesVariables;
            _hasHover = false;
            if (HasDrivers)
                Plan.Mark(_markHover ??= driver => _hasHover |= _engine._registry.FindDriver(driver.SourceId)?.Scope == DriverSourceScope.Host);
            UpdateHoverSubscription(_hasHover && !IsPausedOrSuspended);
        }

        void UpdateHoverSubscription(bool need) {
            if (need && !_hoverObserved) {
                _hoverObserved = true;
                if (HoverLayer != null)
                    HoverLayer.PropertyChanged += OnHoverLayerPropertyChanged;
                _engine._surface.ObservePointer(this);
                if (HoverLayer is Border border && (_isHostOwnedBorder || border.Background == null)) {
                    border.Background = Brushes.Transparent;
                    _ownedTransparentBg = true;
                }
            } else if (!need && _hoverObserved) {
                _hoverObserved = false;
                if (HoverLayer != null)
                    HoverLayer.PropertyChanged -= OnHoverLayerPropertyChanged;
                _previewHovered = false;
                _engine._surface.ForgetPointer(this);
                if (_ownedTransparentBg && HoverLayer is Border border) {
                    border.Background = null;
                    _ownedTransparentBg = false;
                }
            }
        }

        internal void InvokeApply() {
            if (_applying || Disposed)
                return;
            _applying = true;
            try {
                _apply(this);
            } finally {
                _applying = false;
            }
        }

        DriverValue? Evaluate(string slotId, DriverValue basis) {
            var slot = _slots?.GetValueOrDefault(slotId);
            // A view can observe the model change before this binding rebuilds its plan.
            if (slot?.Active?.Invoke(Model) == false) return null;
            var value = !HasDrivers || _suspended || Disposed || Owner.IsPaused && !_engine._surface.IsPaused
                ? basis : Plan.Get(slotId, basis, IsEffectivelyHovered);
            return slot?.Clamp == true ? value.Clamp(slot.Min, slot.Max) : value;
        }

        public double GetNumber(string slotId, double baseValue) =>
            Evaluate(slotId, DriverValue.FromNumber(baseValue))?.AsNumber(baseValue) ?? baseValue;

        public Vector GetVector(string slotId, Vector baseValue) =>
            Evaluate(slotId, DriverValue.FromVector(baseValue))?.AsVector(baseValue) ?? baseValue;

        public bool GetBool(string slotId, bool baseValue) =>
            Evaluate(slotId, DriverValue.FromBool(baseValue))?.AsBool(baseValue) ?? baseValue;

        public Color GetColor(string slotId, Color baseValue) =>
            Evaluate(slotId, DriverValue.FromColor(baseValue))?.AsColor(baseValue) ?? baseValue;

        public string GetString(string slotId, string baseValue) =>
            Evaluate(slotId, DriverValue.FromString(baseValue))?.AsString(baseValue) ?? baseValue;

        public DriverValue GetResource(string slotId, DriverValue basis) =>
            Evaluate(slotId, basis) is { } value && value.SameType(basis) ? value : basis;

        public void Dispose() {
            if (Disposed)
                return;
            Disposed = true;
            UpdateHoverSubscription(false);
            Owner.PausedChanged -= OnOwnerPausedChanged;
            Model.Drivers.Changed -= OnDriversChanged;
            if (Model is INotifyPropertyChanged notify)
                notify.PropertyChanged -= OnModelChanged;
            _engine.RemoveBinding(this);
        }
    }

    sealed class ActionDisposable(Action dispose) : IDisposable {
        Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
