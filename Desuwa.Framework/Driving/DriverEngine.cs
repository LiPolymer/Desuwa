using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Driving;

public interface IDriverValues {
    bool HasDrivers { get; }
    bool Suspended { get; set; }
    double GetNumber(string slotId, double baseValue);
    Vector GetVector(string slotId, Vector baseValue);
    bool GetBool(string slotId, bool baseValue);
    Color GetColor(string slotId, Color baseValue);
    string GetString(string slotId, string baseValue);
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
                if (driver.SourceId == DriverSources.Variable && driver.VariableId is { } dep)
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
                if (driver.SourceId != DriverSources.Variable || driver.VariableId is not { } dep)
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
/// Per-SceneSurface reactive evaluation engine owning the cached variable DAG,
/// demand-driven source instances, single FrameTick loop, and all active bindings.
/// </summary>
internal sealed partial class DriverEngine : IDisposable {
    readonly SceneSurface _surface;
    readonly SceneDocument _document;
    readonly PluginRegistry _registry;
    readonly Dictionary<string, SourceState> _sources = new(StringComparer.Ordinal);
    readonly List<Binding> _bindings = [];
    readonly Dictionary<Guid, int> _watchedVariables = [];

    readonly Dictionary<IDrivable, HashSet<string>> _bypassed = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Guid, SceneVariable> _varById = [];
    readonly Dictionary<Guid, DriverValue> _varValues = [];
    readonly HashSet<Guid> _demandedVars = [];
    readonly HashSet<Guid> _pendingVars = [];
    readonly HashSet<string> _wantedSources = new(StringComparer.Ordinal);
    readonly Action<ValueDriver> _markDriver;
    Dictionary<SceneVariable, Plan> _varPlans = [];
    List<SceneVariable> _varOrder = [];

    bool _branchesChanged;
    bool _hasPointer;
    bool _ticking;
    bool _pointerSubscribed;
    bool _disposed;

    internal bool NeedsPointer => !_disposed && _hasPointer;

    internal DriverEngine(SceneSurface surface) {
        _surface = surface;
        _document = surface.Session.Document;
        _registry = surface.Session.Registry;
        _markDriver = MarkDriver;

        foreach (var factory in _registry.DriverSources.Values)
            _sources[factory.Descriptor.Id] = new SourceState(this, factory);

        _document.Variables.CollectionChanged += OnVariablesCollectionChanged;
        foreach (var variable in _document.Variables)
            variable.PropertyChanged += OnVariablePropertyChanged;
        surface.PausedChanged += OnPausedChanged;
        RebuildGraph();
    }

    internal IDriverValues Bind(
        IDrivable model,
        IReadOnlyDictionary<string, DriverSlot>? slots,
        ElementContext owner,
        Visual? hoverLayer,
        Action apply,
        out IDisposable handle,
        bool isHostOwnedBorder = false) {
        var binding = new Binding(this, model, slots, owner, hoverLayer, apply, isHostOwnedBorder);
        _bindings.Add(binding);
        RefreshBinding(binding);
        handle = binding;
        return binding;
    }

    internal IDisposable WatchVariables(IEnumerable<Guid> ids) {
        var list = ids.ToArray();
        foreach (var id in list)
            _watchedVariables[id] = _watchedVariables.GetValueOrDefault(id) + 1;
        RefreshDemand();
        Step(0);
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
            RefreshDemand();
            Step(0);
        });
    }

    internal bool TryGetVariableValue(Guid id, out DriverValue value) {
        if (_demandedVars.Contains(id) && _varValues.TryGetValue(id, out value))
            return true;
        if (_varById.TryGetValue(id, out var variable)) {
            value = ClampVariable(variable, variable.Value);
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

    bool IsEnabled(IDrivable model, ValueDriver driver) =>
        driver.Enabled && (_bypassed.Count == 0 || !_bypassed.TryGetValue(model, out var slots) || !slots.Contains(driver.Target));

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
        DriverGraph.WouldCreateCycle(_document.Variables, fromVariableId, candidateTargetId);

    void OnVariablesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        if (e.OldItems != null) {
            foreach (SceneVariable old in e.OldItems)
                old.PropertyChanged -= OnVariablePropertyChanged;
        }
        if (e.NewItems != null) {
            foreach (SceneVariable added in e.NewItems)
                added.PropertyChanged += OnVariablePropertyChanged;
        }
        if (e.Action == NotifyCollectionChangedAction.Reset) {
            foreach (var v in _varById.Values)
                v.PropertyChanged -= OnVariablePropertyChanged;
            foreach (var v in _document.Variables)
                v.PropertyChanged += OnVariablePropertyChanged;
        }
        RebuildGraph(typesChanged: true);
        RefreshDemand();
        Step(0);
    }

    void OnVariablePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(SceneVariable.Drivers) or nameof(SceneVariable.Kind)) {
            RebuildGraph(typesChanged: e.PropertyName == nameof(SceneVariable.Kind));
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
        var plans = new Dictionary<SceneVariable, Plan>(_document.Variables.Count);
        foreach (var variable in _document.Variables)
            _varById[variable.Id] = variable;
        foreach (var variable in _document.Variables) {
            var previous = _varPlans.GetValueOrDefault(variable);
            plans.Add(variable, !typesChanged && previous?.Drivers == variable.Drivers ? previous : new Plan(this, variable, null, previous));
        }
        if (typesChanged)
            foreach (var binding in _bindings)
                if (binding.UsesVariables) binding.SyncDrivers();
        _varPlans = plans;
        _varOrder = DriverGraph.TopologicalOrder(_document.Variables);
    }

    void MarkDriver(ValueDriver driver) {
        if (driver.SourceId == DriverSources.Variable && driver.VariableId is { } dep) {
            _demandedVars.Add(dep);
            return;
        }
        if (!_sources.TryGetValue(driver.SourceId, out var state))
            return;
        if (state.Factory.Descriptor.Activity.HasFlag(PresentationActivity.Pointer))
            _hasPointer = true;
        _wantedSources.Add(driver.SourceId);
    }

    void RefreshDemand() {
        if (_disposed)
            return;
        _demandedVars.Clear();
        _wantedSources.Clear();
        bool hadPointer = _hasPointer;
        _hasPointer = false;

        if (!_surface.IsPaused) {
            foreach (var id in _watchedVariables.Keys)
                _demandedVars.Add(id);
            foreach (var binding in _bindings)
                if (!binding.IsPausedOrSuspended && binding.HasDrivers)
                    binding.Plan.Mark(_markDriver);
            // The reverse topological pass discovers each dependency before its turn.
            for (int i = _varOrder.Count - 1; i >= 0; i--)
                if (_demandedVars.Contains(_varOrder[i].Id))
                    _varPlans[_varOrder[i]].Mark(_markDriver);
        }

        foreach (var (id, state) in _sources)
            state.SetActive(_wantedSources.Contains(id));

        if (_hasPointer && !_pointerSubscribed) {
            _pointerSubscribed = true;
            _surface.PointerChanged += OnPointerChanged;
        } else if (!_hasPointer && _pointerSubscribed) {
            _pointerSubscribed = false;
            _surface.PointerChanged -= OnPointerChanged;
        }
        if (hadPointer != _hasPointer)
            _surface.NotifyPointerPreviewRequirementChanged();

        if (_wantedSources.Count == 0 && _demandedVars.Count == 0)
            StopTicking();
    }

    void PrepareFrame(double dtSeconds) {
        if (_wantedSources.Count == 0)
            return;
        var elapsed = _surface.Session.Clock.Elapsed;
        foreach (var state in _sources.Values) {
            if (state.Active)
                state.Instance.PrepareFrame(elapsed, dtSeconds);
        }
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
        PrepareFrame(0);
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
        // Resolve newly requested child stacks before returning to the UI. Never advance time twice.
        do {
            if (_branchesChanged) {
                _branchesChanged = false;
                foreach (var binding in _bindings)
                    if (binding.Plan.HasContainers) binding.UpdateEnabledDrivers();
                RefreshDemand();
            }
            PrepareFrame(dtSeconds);
            needsMore = EvaluateVariables(dtSeconds);
            for (int i = 0; i < _bindings.Count; i++) {
                var binding = _bindings[i];
                needsMore |= EvaluateBinding(binding, dtSeconds, forceApply: ReferenceEquals(binding.Model, forceModel));
            }
            dtSeconds = 0;
        } while (_branchesChanged && ++passes <= DriverTree.MaxDepth + _varOrder.Count);
        if (needsMore || _branchesChanged)
            EnsureTicking();
        else
            StopTicking();
    }

    static DriverValue ClampVariable(SceneVariable variable, DriverValue current) =>
        variable.Clamp ? current.Clamp(variable.Min, variable.Max) : current;

    bool EvaluateVariables(double dtSeconds) {
        _pendingVars.Clear();
        if (_demandedVars.Count == 0)
            return false;
        bool needsMore = false;
        foreach (var variable in _varOrder) {
            if (!_demandedVars.Contains(variable.Id))
                continue;
            var plan = _varPlans[variable];
            plan.Run(false, dtSeconds, ref needsMore);
            if (plan.Pending) _pendingVars.Add(variable.Id);
            else _varValues[variable.Id] = ClampVariable(variable, plan.Get(SceneVariable.ValueTarget, variable.Value));
        }
        return needsMore;
    }

    bool EvaluateBinding(Binding binding, double dtSeconds, bool forceApply) {
        if (binding.IsPausedOrSuspended || (!binding.HasDrivers && !forceApply))
            return false;

        bool needsMore = false;
        bool changed = binding.Plan.Run(binding.IsEffectivelyHovered, dtSeconds, ref needsMore);
        if (binding.Plan.Pending) {
            binding.PendingApply = true;
            return needsMore;
        }
        if (changed || forceApply || binding.PendingApply) {
            binding.PendingApply = false;
            binding.InvokeApply();
            binding.Owner.InvalidatePresentation();
        }
        return needsMore;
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
        StopTicking();
        if (_pointerSubscribed) {
            _pointerSubscribed = false;
            _surface.PointerChanged -= OnPointerChanged;
        }
        _surface.PausedChanged -= OnPausedChanged;
        _document.Variables.CollectionChanged -= OnVariablesCollectionChanged;
        foreach (var v in _document.Variables)
            v.PropertyChanged -= OnVariablePropertyChanged;
        foreach (var binding in _bindings.ToArray())
            binding.Dispose();
        _bindings.Clear();
        foreach (var state in _sources.Values)
            state.Dispose();
        _sources.Clear();
    }

    sealed class SourceState : IDisposable {
        readonly DriverEngine _engine;
        IDriverRuntime? _instance;
        bool _active;

        internal IDriverSourceFactory Factory { get; }
        internal bool Active => _active && _instance != null;
        internal IDriverRuntime Instance => _instance!;

        internal SourceState(DriverEngine engine, IDriverSourceFactory factory) {
            _engine = engine;
            Factory = factory;
        }

        internal void SetActive(bool want) {
            if (_active == want)
                return;
            if (want) {
                if (_instance == null) {
                    _instance = Factory.Create(_engine._surface);
                    _instance.Woke += _engine.OnSourceWoke;
                }
                _active = true;
                _instance.SetActive(true);
            } else {
                _active = false;
                _instance?.SetActive(false);
            }
        }

        public void Dispose() {
            if (_instance == null)
                return;
            if (_active) {
                _active = false;
                _instance.SetActive(false);
            }
            _instance.Woke -= _engine.OnSourceWoke;
            _instance.Dispose();
            _instance = null;
        }
    }

    sealed class Binding : IDriverValues, IPreviewPointerTarget, IDisposable {
        readonly DriverEngine _engine;
        readonly IReadOnlyDictionary<string, DriverSlot>? _slots;
        readonly Action _apply;
        Action<ValueDriver>? _markHover;
        readonly bool _isHostOwnedBorder;

        bool _suspended;
        bool _hasHover;
        bool _hoverObserved;
        bool _ownedTransparentBg;
        bool _previewHovered;
        bool _applying;

        internal IDrivable Model { get; }
        internal ElementContext Owner { get; }
        internal Visual? HoverLayer { get; }
        internal Plan Plan { get; private set; } = null!;
        internal bool Disposed { get; private set; }

        public bool HasDrivers { get; private set; }
        internal bool PendingApply { get; set; }
        internal bool UsesVariables { get; private set; }
        public Visual Layer => HoverLayer ?? Owner.Host;
        internal bool IsPausedOrSuspended => Disposed || _suspended || Owner.IsPaused;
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
            Action apply,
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

        void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
            if (Disposed)
                return;
            if (e.PropertyName != nameof(IDrivable.Drivers)) {
                if (HasDrivers && !_applying)
                    _engine.RefreshBinding(this, demandChanged: false);
                return;
            }
            if (Plan.Drivers == Model.Drivers)
                return;
            // A plugin may bind multiple properties to the same model. Update all
            // stacks before any apply callback observes the new driver list.
            foreach (var binding in _engine._bindings) {
                if (ReferenceEquals(binding.Model, Model))
                    binding.SyncDrivers();
            }
            _engine.RefreshDemand();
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
            if (Model.Drivers.Count == 0 && Plan is { Drivers.Count: > 0 })
                _engine._surface.Session.DriverPhases.Prune(Model);
            Plan = Model.Drivers.Count == 0 ? Plan.Empty : new Plan(_engine, Model, _slots, Plan);
            UpdateEnabledDrivers();
        }

        internal void UpdateEnabledDrivers() {
            HasDrivers = Plan.Drivers.Count > 0;
            UsesVariables = Plan.UsesVariables;
            _hasHover = false;
            if (HasDrivers)
                Plan.Mark(_markHover ??= driver => _hasHover |= _engine._registry.FindDriverSource(driver.SourceId)?.Scope == DriverSourceScope.Host);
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
                _apply();
            } finally {
                _applying = false;
            }
        }

        DriverValue Evaluate(string slotId, DriverValue baseValue) {
            if (!HasDrivers || _suspended || Disposed)
                return baseValue;
            return Plan.Get(slotId, baseValue, IsEffectivelyHovered);
        }

        public double GetNumber(string slotId, double baseValue) {
            var value = Evaluate(slotId, DriverValue.FromNumber(baseValue)).AsNumber(baseValue);
            if (_slots != null && _slots.TryGetValue(slotId, out var slot) && slot.Clamp)
                value = Math.Clamp(value, slot.Min, slot.Max);
            return value;
        }

        public Vector GetVector(string slotId, Vector baseValue) {
            var value = Evaluate(slotId, DriverValue.FromVector(baseValue));
            if (_slots != null && _slots.TryGetValue(slotId, out var slot) && slot.Clamp)
                value = value.Clamp(slot.Min, slot.Max);
            return value.AsVector(baseValue);
        }

        public bool GetBool(string slotId, bool baseValue) =>
            Evaluate(slotId, DriverValue.FromBool(baseValue)).AsBool(baseValue);

        public Color GetColor(string slotId, Color baseValue) =>
            Evaluate(slotId, DriverValue.FromColor(baseValue)).AsColor(baseValue);

        public string GetString(string slotId, string baseValue) =>
            Evaluate(slotId, DriverValue.FromString(baseValue)).AsString(baseValue);

        public void Dispose() {
            if (Disposed)
                return;
            Disposed = true;
            UpdateHoverSubscription(false);
            Owner.PausedChanged -= OnOwnerPausedChanged;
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
