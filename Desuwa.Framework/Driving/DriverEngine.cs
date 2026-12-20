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
        var map = new Dictionary<Guid, SceneVariable>();
        foreach (var v in variables)
            map[v.Id] = v;

        var state = new Dictionary<Guid, int>(); // 1 = visiting, 2 = visited
        foreach (var v in map.Values) {
            if (HasCycle(v.Id, map, state))
                throw new JsonException($"Cycle detected in scene variables involving '{v.Name}'.");
        }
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
            foreach (var driver in variable.Drivers) {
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
            foreach (var driver in v.Drivers) {
                if (driver.SourceId != DriverSources.Variable || driver.VariableId is not { } dep)
                    continue;
                if (!map.ContainsKey(dep) || dep == v.Id || !seen.Add(dep))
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
        return ordered;
    }

    static bool HasCycle(Guid id, Dictionary<Guid, SceneVariable> map, Dictionary<Guid, int> state) {
        if (state.TryGetValue(id, out var s))
            return s == 1;
        state[id] = 1;
        if (map.TryGetValue(id, out var v)) {
            foreach (var driver in v.Drivers) {
                if (driver.SourceId == DriverSources.Variable && driver.VariableId is { } dep && map.ContainsKey(dep)) {
                    if (HasCycle(dep, map, state))
                        return true;
                }
            }
        }
        state[id] = 2;
        return false;
    }
}

/// <summary>
/// Per-SceneSurface reactive evaluation engine owning the cached variable DAG,
/// demand-driven source instances, single FrameTick loop, and all active bindings.
/// </summary>
internal sealed class DriverEngine : IDisposable {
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
    readonly HashSet<string> _wantedSources = new(StringComparer.Ordinal);
    Dictionary<SceneVariable, Sample[]> _varSamples = [];
    List<SceneVariable> _varOrder = [];

    // The signal is also the previous output of the smoothing filter.
    readonly record struct Sample(ValueDriver? Driver, DriverValue Signal);

    bool _hasPointer;
    bool _ticking;
    bool _pointerSubscribed;
    bool _disposed;

    internal bool NeedsPointer => !_disposed && _hasPointer;

    internal DriverEngine(SceneSurface surface) {
        _surface = surface;
        _document = surface.Session.Document;
        _registry = surface.Session.Registry;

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

    internal bool TryGetDriverSample(IDrivable model, int index, out DriverValue signal) {
        signal = default;
        if (_disposed || _surface.IsPaused || (uint)index >= (uint)model.Drivers.Count)
            return false;
        Sample sample = default;
        if (model is SceneVariable variable) {
            if (!_demandedVars.Contains(variable.Id) || !_varSamples.TryGetValue(variable, out var samples) ||
                (uint)index >= (uint)samples.Length)
                return false;
            sample = samples[index];
        } else {
            foreach (var binding in _bindings) {
                if (ReferenceEquals(binding.Model, model) && !binding.IsPausedOrSuspended && binding.Drivers == model.Drivers) {
                    sample = binding.Samples[index];
                    break;
                }
            }
        }
        if (sample.Driver == null || !ReferenceEquals(sample.Driver, model.Drivers[index]))
            return false;
        signal = sample.Signal;
        return true;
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
        RebuildGraph();
        RefreshDemand();
        Step(0);
    }

    void OnVariablePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(SceneVariable.Drivers) or nameof(SceneVariable.Kind)) {
            RebuildGraph();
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

    void RebuildGraph() {
        _varById.Clear();
        _varValues.Clear();
        var samples = new Dictionary<SceneVariable, Sample[]>(_document.Variables.Count);
        foreach (var variable in _document.Variables) {
            _varById[variable.Id] = variable;
            samples.Add(variable, ResizeSamples(_varSamples.GetValueOrDefault(variable), variable.Drivers.Count));
        }
        _varSamples = samples;
        _varOrder = DriverGraph.TopologicalOrder(_document.Variables);
    }

    static Sample[] ResizeSamples(Sample[]? samples, int count) {
        if (count == 0)
            return [];
        Array.Resize(ref samples, count);
        return samples;
    }

    void RefreshDemand() {
        if (_disposed)
            return;
        _demandedVars.Clear();
        _wantedSources.Clear();
        bool hadPointer = _hasPointer;
        _hasPointer = false;

        void MarkSource(string sourceId) {
            if (!_sources.TryGetValue(sourceId, out var state))
                return;
            var desc = state.Factory.Descriptor;
            if (desc.LiveOnly && _surface.Session.IsPreview)
                return;
            if (desc.Activity.HasFlag(PresentationActivity.Pointer))
                _hasPointer = true;
            _wantedSources.Add(sourceId);
        }

        void MarkVariable(Guid id) {
            if (!_varById.TryGetValue(id, out var variable) || !_demandedVars.Add(id))
                return;
            foreach (var d in variable.Drivers) {
                if (!IsEnabled(variable, d))
                    continue;
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } dep)
                    MarkVariable(dep);
                else
                    MarkSource(d.SourceId);
            }
        }

        if (!_surface.IsPaused) {
            foreach (var id in _watchedVariables.Keys)
                MarkVariable(id);
        }

        foreach (var binding in _bindings) {
            if (_surface.IsPaused || binding.IsPausedOrSuspended || !binding.HasDrivers)
                continue;
            foreach (var d in binding.Drivers) {
                if (!IsEnabled(binding.Model, d))
                    continue;
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } varId)
                    MarkVariable(varId);
                else
                    MarkSource(d.SourceId);
            }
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
        if (needsMore)
            EnsureTicking();
    }

    void Step(double dtSeconds, IDrivable? forceModel = null) {
        if (_disposed || _surface.IsPaused)
            return;
        PrepareFrame(dtSeconds);
        bool needsMore = EvaluateVariables(dtSeconds);
        for (int i = 0; i < _bindings.Count; i++) {
            var binding = _bindings[i];
            needsMore |= EvaluateBinding(binding, dtSeconds, forceApply: ReferenceEquals(binding.Model, forceModel));
        }
        if (needsMore)
            EnsureTicking();
        else
            StopTicking();
    }

    static DriverValue ClampVariable(SceneVariable variable, DriverValue current) =>
        variable.Kind == DriverValueKind.Number && variable.Clamp
            ? DriverValue.FromNumber(Math.Clamp(current.AsNumber(), variable.Min, variable.Max))
            : current;

    bool EvaluateVariables(double dtSeconds) {
        if (_demandedVars.Count == 0)
            return false;
        bool needsMore = false;
        foreach (var variable in _varOrder) {
            if (!_demandedVars.Contains(variable.Id))
                continue;
            var current = variable.Value;
            var samples = _varSamples[variable];
            for (int i = 0; i < variable.Drivers.Count; i++) {
                var driver = variable.Drivers[i];
                var sample = SampleDriver(variable, i, driver, false, dtSeconds, samples[i], ref needsMore);
                samples[i] = sample;
                if (sample.Driver != null)
                    current = DriverMath.Apply(current, driver, sample.Signal);
            }
            _varValues[variable.Id] = ClampVariable(variable, current);
        }
        return needsMore;
    }

    bool EvaluateBinding(Binding binding, double dtSeconds, bool forceApply) {
        if (binding.IsPausedOrSuspended || (!binding.HasDrivers && !forceApply))
            return false;

        bool needsMore = false;
        bool changed = false;
        bool hovered = binding.IsEffectivelyHovered;

        for (int i = 0; i < binding.Drivers.Count; i++) {
            var driver = binding.Drivers[i];
            ref var cached = ref binding.Samples[i];
            var sample = SampleDriver(binding.Model, i, driver, hovered, dtSeconds, cached, ref needsMore);
            if (!ReferenceEquals(cached.Driver, sample.Driver) || cached.Signal != sample.Signal) {
                cached = sample;
                changed = true;
            }
        }

        if (changed || forceApply) {
            binding.InvokeApply();
            binding.Owner.InvalidatePresentation();
        }
        return needsMore;
    }

    Sample SampleDriver(IDrivable owner, int index, ValueDriver driver, bool isHovered,
        double dtSeconds, in Sample previous, ref bool needsMore) {
        if (!IsEnabled(owner, driver))
            return default;

        DriverValue raw;
        bool smooth;
        if (driver.SourceId == DriverSources.Variable) {
            if (driver.VariableId is not { } id || !_demandedVars.Contains(id) || !_varValues.TryGetValue(id, out raw))
                return default;
            smooth = true;
        } else {
            if (!_sources.TryGetValue(driver.SourceId, out var state) || !state.Active)
                return default;
            var ctx = new DriverSampleContext(owner, index, isHovered, _surface.NormalizedPointer);
            raw = state.Instance.Sample(driver, ctx, out bool sourceNeedsMore);
            needsMore |= sourceNeedsMore;
            smooth = state.Factory.Descriptor.Parameters.HasFlag(DriverSourceParams.Smoothing);
        }

        if (!smooth || raw.Kind != DriverValueKind.Number || driver.Smoothing <= 0.001)
            return new(driver, raw);

        double target = raw.AsNumber();
        double prior = previous.Driver is { } old && old.SourceId == driver.SourceId &&
            old.VariableId == driver.VariableId && old.Target == driver.Target ? previous.Signal.AsNumber() : 0;
        double next = prior + (target - prior) * DriverMath.DampingAlpha(dtSeconds, driver.Smoothing);
        if (Math.Abs(target - next) < DriverMath.SettleEpsilon)
            return new(driver, raw);
        needsMore = true;
        return new(driver, DriverValue.FromNumber(next));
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
        IDriverSourceInstance? _instance;
        bool _active;

        internal IDriverSourceFactory Factory { get; }
        internal bool Active => _active && _instance != null;
        internal IDriverSourceInstance Instance => _instance!;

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
        internal ImmutableList<ValueDriver> Drivers { get; private set; } = [];
        internal Sample[] Samples { get; private set; } = [];
        internal bool Disposed { get; private set; }

        public bool HasDrivers { get; private set; }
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
            if (Disposed || e.PropertyName != nameof(IDrivable.Drivers) || Drivers == Model.Drivers)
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

        void SyncDrivers() {
            Drivers = Model.Drivers;
            Samples = ResizeSamples(Samples, Drivers.Count);
            UpdateEnabledDrivers();
        }

        internal void UpdateEnabledDrivers() {
            HasDrivers = false;
            UsesVariables = false;
            _hasHover = false;
            for (int i = 0; i < Drivers.Count; i++) {
                var driver = Drivers[i];
                if (!_engine.IsEnabled(Model, driver)) {
                    Samples[i] = default;
                    continue;
                }
                HasDrivers = true;
                _hasHover |= driver.SourceId == DriverSources.Hover;
                UsesVariables |= driver.SourceId == DriverSources.Variable;
            }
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
            var current = baseValue;
            for (int i = 0; i < Drivers.Count; i++) {
                var driver = Drivers[i];
                if (driver.Target == slotId && ReferenceEquals(Samples[i].Driver, driver))
                    current = DriverMath.Apply(current, driver, Samples[i].Signal);
            }
            return current;
        }

        public double GetNumber(string slotId, double baseValue) {
            var value = Evaluate(slotId, DriverValue.FromNumber(baseValue)).AsNumber(baseValue);
            if (_slots != null && _slots.TryGetValue(slotId, out var slot) && slot.Clamp)
                value = Math.Clamp(value, slot.Min, slot.Max);
            return value;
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
