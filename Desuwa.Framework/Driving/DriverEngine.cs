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

    Dictionary<Guid, SceneVariable> _varById = [];
    List<SceneVariable> _varOrder = [];
    Dictionary<Guid, DriverValue> _varValues = [];
    Dictionary<Guid, double[]> _varSmoothed = [];
    HashSet<Guid> _demandedVars = [];

    bool _graphDirty = true;
    bool _demandDirty = true;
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
        _demandDirty = true;
        RefreshDemand();
        if (binding.UsesVariables)
            EvaluateVariables(dtSeconds: 0, out _);
        EvaluateBinding(binding, dtSeconds: 0, forceApply: true);
        handle = binding;
        return binding;
    }

    internal IDisposable WatchVariables(IEnumerable<Guid> ids) {
        var list = ids.ToArray();
        foreach (var id in list)
            _watchedVariables[id] = _watchedVariables.GetValueOrDefault(id) + 1;
        _demandDirty = true;
        RefreshDemand();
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
            _demandDirty = true;
            RefreshDemand();
        });
    }

    internal bool TryGetVariableValue(Guid id, out DriverValue value) {
        if (_graphDirty)
            RebuildGraph();
        return _varValues.TryGetValue(id, out value);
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
        _graphDirty = true;
        _demandDirty = true;
        Step(dtSeconds: 0, forceApplyAll: true);
    }

    void OnVariablePropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(SceneVariable.Drivers) or nameof(SceneVariable.Kind)) {
            _graphDirty = true;
            _demandDirty = true;
        }
        Step(dtSeconds: 0, forceApplyAll: false);
    }

    void OnPausedChanged(bool _) {
        if (_disposed)
            return;
        _demandDirty = true;
        RefreshDemand();
        if (!_surface.IsPaused)
            Step(dtSeconds: 0, forceApplyAll: true);
    }

    void OnPointerChanged() {
        if (_disposed || !_hasPointer)
            return;
        Step(dtSeconds: 0, forceApplyAll: false);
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
        bool needsMore = Step(delta.TotalSeconds, forceApplyAll: false);
        if (!needsMore)
            StopTicking();
    }

    void RebuildGraph() {
        _graphDirty = false;
        _varById = new Dictionary<Guid, SceneVariable>(_document.Variables.Count);
        foreach (var v in _document.Variables)
            _varById[v.Id] = v;
        _varOrder = DriverGraph.TopologicalOrder(_document.Variables);

        var nextValues = new Dictionary<Guid, DriverValue>(_varById.Count);
        var nextSmoothed = new Dictionary<Guid, double[]>(_varById.Count);
        foreach (var v in _varById.Values) {
            nextValues[v.Id] = _varValues.TryGetValue(v.Id, out var prev) && prev.Kind == v.Kind ? prev : v.Value;
            var oldArr = _varSmoothed.GetValueOrDefault(v.Id);
            var arr = new double[v.Drivers.Count];
            if (oldArr != null && oldArr.Length == arr.Length)
                Array.Copy(oldArr, arr, arr.Length);
            nextSmoothed[v.Id] = arr;
        }
        _varValues = nextValues;
        _varSmoothed = nextSmoothed;
    }

    void RefreshDemand() {
        if (_disposed)
            return;
        if (_graphDirty)
            RebuildGraph();
        _demandDirty = false;

        _demandedVars.Clear();
        var wantedSources = new HashSet<string>(StringComparer.Ordinal);
        bool hadPointer = _hasPointer;
        _hasPointer = false;

        void MarkSource(string sourceId) {
            if (!_sources.TryGetValue(sourceId, out var state))
                return;
            var desc = state.Factory.Descriptor;
            if (desc.Activity.HasFlag(PresentationActivity.Pointer))
                _hasPointer = true;
            wantedSources.Add(sourceId);
        }

        void MarkVariable(Guid id) {
            if (!_demandedVars.Add(id) || !_varById.TryGetValue(id, out var variable))
                return;
            foreach (var d in variable.Drivers) {
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } dep)
                    MarkVariable(dep);
                else
                    MarkSource(d.SourceId);
            }
        }

        foreach (var id in _watchedVariables.Keys)
            MarkVariable(id);

        foreach (var binding in _bindings) {
            if (binding.IsPausedOrSuspended)
                continue;
            foreach (var d in binding.Drivers) {
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } varId)
                    MarkVariable(varId);
                else
                    MarkSource(d.SourceId);
            }
        }

        bool live = !_surface.IsPaused && !_surface.Session.IsPreview;
        foreach (var (id, state) in _sources) {
            bool want = wantedSources.Contains(id) && !_surface.IsPaused && (live || !state.Factory.Descriptor.LiveOnly);
            state.SetActive(want);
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

        if (_surface.IsPaused)
            StopTicking();
    }

    bool Step(double dtSeconds, bool forceApplyAll) {
        if (_disposed)
            return false;
        if (_graphDirty)
            RebuildGraph();
        if (_demandDirty)
            RefreshDemand();

        var elapsed = _surface.Session.Clock.Elapsed;
        foreach (var state in _sources.Values) {
            if (state.Active)
                state.Instance.PrepareFrame(elapsed, dtSeconds);
        }

        bool needsMore = EvaluateVariables(dtSeconds, out var changedVars);

        // 2. Push to active bindings whose dependencies changed (or force).
        for (int i = 0; i < _bindings.Count; i++) {
            var binding = _bindings[i];
            if (binding.Disposed)
                continue;
            bool bindingNeedsMore = EvaluateBinding(binding, dtSeconds, forceApply: forceApplyAll || binding.UsesAny(changedVars));
            if (bindingNeedsMore)
                needsMore = true;
        }

        if (needsMore && !_surface.IsPaused)
            EnsureTicking();
        return needsMore;
    }

    bool EvaluateVariables(double dtSeconds, out HashSet<Guid> changedVars) {
        bool needsMore = false;
        changedVars = [];
        foreach (var variable in _varOrder) {
            if (!_demandedVars.Contains(variable.Id))
                continue;
            var current = variable.Value;
            var smoothed = _varSmoothed[variable.Id];
            if (smoothed.Length != variable.Drivers.Count)
                smoothed = _varSmoothed[variable.Id] = new double[variable.Drivers.Count];

            for (int i = 0; i < variable.Drivers.Count; i++) {
                var driver = variable.Drivers[i];
                if (!SampleDriver(variable, i, driver, isHovered: false, dtSeconds, ref smoothed[i],
                        out var signal, out var driverNeedsMore))
                    continue;
                if (driverNeedsMore)
                    needsMore = true;
                current = DriverMath.Apply(current, driver, signal);
            }
            if (variable.Kind == DriverValueKind.Number && variable.Clamp)
                current = DriverValue.FromNumber(Math.Clamp(current.AsNumber(), variable.Min, variable.Max));

            if (!_varValues.TryGetValue(variable.Id, out var prev) || prev != current) {
                _varValues[variable.Id] = current;
                changedVars.Add(variable.Id);
            }
        }
        return needsMore;
    }

    bool EvaluateBinding(Binding binding, double dtSeconds, bool forceApply) {
        if (binding.Disposed)
            return false;
        if (binding.Drivers.Count == 0 || binding.Suspended) {
            if (forceApply)
                binding.InvokeApply();
            return false;
        }
        if (binding.Owner.IsPaused)
            return false;

        bool needsMore = false;
        bool changed = false;
        bool hovered = binding.IsEffectivelyHovered;

        for (int i = 0; i < binding.Drivers.Count; i++) {
            var driver = binding.Drivers[i];
            if (!SampleDriver(binding.Model, i, driver, hovered, dtSeconds, ref binding.Smoothed[i],
                    out var signal, out var driverNeedsMore))
                continue;
            if (driverNeedsMore)
                needsMore = true;
            if (!binding.HasCached[i] || binding.Cached[i] != signal) {
                binding.HasCached[i] = true;
                binding.Cached[i] = signal;
                changed = true;
            }
        }

        if (changed || forceApply) {
            binding.InvokeApply();
            binding.Owner.InvalidatePresentation();
        }
        if (needsMore && !_surface.IsPaused)
            EnsureTicking();
        return needsMore;
    }

    bool SampleDriver(
        object owner,
        int index,
        ValueDriver driver,
        bool isHovered,
        double dtSeconds,
        ref double smoothed,
        out DriverValue signal,
        out bool needsMore) {
        needsMore = false;
        if (driver.SourceId == DriverSources.Variable) {
            if (driver.VariableId is not { } varId || !_varValues.TryGetValue(varId, out var rawVar)) {
                signal = default;
                return false; // dangling variable: skip safely, keep base value
            }
            if (rawVar.Kind == DriverValueKind.Number && driver.Smoothing > 0.001) {
                double target = rawVar.AsNumber();
                double alpha = DriverMath.DampingAlpha(dtSeconds, driver.Smoothing);
                double next = smoothed + (target - smoothed) * alpha;
                if (Math.Abs(target - next) < DriverMath.SettleEpsilon)
                    next = target;
                else
                    needsMore = true;
                smoothed = next;
                signal = DriverValue.FromNumber(next);
            } else {
                signal = rawVar;
            }
            return true;
        }

        if (!_sources.TryGetValue(driver.SourceId, out var state) || !state.Active) {
            signal = default;
            return false;
        }

        var ctx = new DriverSampleContext(owner, index, isHovered, _surface.NormalizedPointer);
        var raw = state.Instance.Sample(driver, ctx, out needsMore);

        if (state.Factory.Descriptor.Parameters.HasFlag(DriverSourceParams.Smoothing) &&
            raw.Kind == DriverValueKind.Number) {
            double target = raw.AsNumber();
            double alpha = DriverMath.DampingAlpha(dtSeconds, driver.Smoothing);
            double next = smoothed + (target - smoothed) * alpha;
            if (Math.Abs(target - next) < DriverMath.SettleEpsilon)
                next = target;
            else
                needsMore = true;
            smoothed = next;
            signal = DriverValue.FromNumber(next);
        } else {
            signal = raw;
        }
        return true;
    }

    void RemoveBinding(Binding binding) {
        _bindings.Remove(binding);
        _demandDirty = true;
        if (!_disposed)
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
        readonly HashSet<Guid> _usedVars = [];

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
        internal double[] Smoothed { get; private set; } = [];
        internal DriverValue[] Cached { get; private set; } = [];
        internal bool[] HasCached { get; private set; } = [];
        internal bool Disposed { get; private set; }

        public bool HasDrivers => Drivers.Count != 0;
        internal bool UsesVariables => _usedVars.Count != 0;
        public Visual Layer => HoverLayer ?? Owner.Host;
        internal bool IsPausedOrSuspended => Disposed || _suspended || Owner.IsPaused;
        internal bool IsEffectivelyHovered => _hasHover && (_previewHovered || (HoverLayer ?? Owner.Host) is InputElement { IsPointerOver: true });

        public bool Suspended {
            get => _suspended;
            set {
                if (_suspended == value || Disposed)
                    return;
                _suspended = value;
                _engine._demandDirty = true;
                _engine.RefreshDemand();
                if (!value) {
                    if (UsesVariables)
                        _engine.EvaluateVariables(0, out _);
                    _engine.EvaluateBinding(this, 0, forceApply: true);
                }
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
            if (hoverLayer != null)
                hoverLayer.PropertyChanged += OnHoverLayerPropertyChanged;
            owner.PausedChanged += OnOwnerPausedChanged;
            SyncDrivers(model.Drivers);
        }

        void OnOwnerPausedChanged(bool paused) {
            if (Disposed)
                return;
            _engine._demandDirty = true;
            _engine.RefreshDemand();
            if (!paused && !_suspended) {
                if (UsesVariables)
                    _engine.EvaluateVariables(0, out _);
                _engine.EvaluateBinding(this, 0, forceApply: true);
            }
        }

        void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
            if (Disposed || e.PropertyName != nameof(IDrivable.Drivers))
                return;
            SyncDrivers(Model.Drivers);
            _engine._demandDirty = true;
            _engine.RefreshDemand();
            if (UsesVariables)
                _engine.EvaluateVariables(0, out _);
            _engine.EvaluateBinding(this, 0, forceApply: true);
        }

        void OnHoverLayerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change) {
            if (Disposed || !_hasHover || _suspended || change.Property != InputElement.IsPointerOverProperty)
                return;
            _engine.EvaluateBinding(this, 0, forceApply: false);
        }

        public void SetPreviewPointerOver(bool over) {
            if (Disposed || _previewHovered == over)
                return;
            _previewHovered = over;
            if (_hasHover && !_suspended)
                _engine.EvaluateBinding(this, 0, forceApply: false);
        }

        void SyncDrivers(ImmutableList<ValueDriver> next) {
            var oldDrivers = Drivers;
            var oldSmoothed = Smoothed;
            Drivers = next;

            var smoothed = new double[next.Count];
            var cached = new DriverValue[next.Count];
            var hasCached = new bool[next.Count];
            _usedVars.Clear();
            bool hasHover = false;

            for (int i = 0; i < next.Count; i++) {
                var d = next[i];
                bool reused = i < oldDrivers.Count && oldDrivers[i].Target == d.Target && oldDrivers[i].SourceId == d.SourceId;
                smoothed[i] = reused ? oldSmoothed[i] : 0;
                if (d.SourceId == DriverSources.Hover)
                    hasHover = true;
                if (d.SourceId == DriverSources.Variable && d.VariableId is { } varId)
                    _usedVars.Add(varId);
            }

            Smoothed = smoothed;
            Cached = cached;
            HasCached = hasCached;
            _hasHover = hasHover;
            UpdateHoverSubscription(hasHover);
        }

        void UpdateHoverSubscription(bool need) {
            if (need && !_hoverObserved) {
                _hoverObserved = true;
                _engine._surface.ObservePointer(this);
                if (HoverLayer is Border border && (_isHostOwnedBorder || border.Background == null)) {
                    border.Background = Brushes.Transparent;
                    _ownedTransparentBg = true;
                }
            } else if (!need && _hoverObserved) {
                _hoverObserved = false;
                _previewHovered = false;
                _engine._surface.ForgetPointer(this);
                if (_ownedTransparentBg && HoverLayer is Border border) {
                    border.Background = null;
                    _ownedTransparentBg = false;
                }
            }
        }

        internal bool UsesAny(HashSet<Guid> changedVars) {
            if (changedVars.Count == 0 || _usedVars.Count == 0)
                return false;
            foreach (var id in changedVars) {
                if (_usedVars.Contains(id))
                    return true;
            }
            return false;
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
            if (Drivers.Count == 0 || _suspended || Disposed)
                return baseValue;
            var current = baseValue;
            for (int i = 0; i < Drivers.Count; i++) {
                var driver = Drivers[i];
                if (driver.Target == slotId && HasCached[i])
                    current = DriverMath.Apply(current, driver, Cached[i]);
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
            if (HoverLayer != null)
                HoverLayer.PropertyChanged -= OnHoverLayerPropertyChanged;
            _engine.RemoveBinding(this);
        }
    }

    sealed class ActionDisposable(Action dispose) : IDisposable {
        Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
