using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Runtime;

public sealed class ModifierContext : IPreviewPointerTarget {
    readonly CancellationTokenSource _lifetime = new();
    List<IDisposable>? _driverHandles;
    List<DeferredDriverValues>? _deferredBindings;
    Action? _previewPointerChanged;
    Action<bool>? _pausedChanged;
    Action? _pointerChanged;
    Action<TimeSpan>? _frameTick;
    bool _ended;

    public ElementContext Element { get; }
    public CancellationToken Lifetime { get; }
    public Control Target { get; private set; }
    public event Action? TargetChanged;
    public bool IsPreviewPointerOver { get; private set; }
    public bool IsPaused => Element.IsPaused;
    public Point? PointerPosition => Element.PointerPosition;
    public Point? NormalizedPointer => Element.NormalizedPointer;
    internal Modifier? Model { get; set; }
    internal IReadOnlyDictionary<string, DriverSlot>? DriverSlots { get; set; }
    internal Control Layer => Wrapper ?? Target;
    internal Decorator? Wrapper { get; set; }
    Visual IPreviewPointerTarget.Layer => Layer;
    void IPreviewPointerTarget.SetPreviewPointerOver(bool over) => PreviewPointer(over);

    /// <summary>Bind this modifier's declared driver slots to an apply callback writing visual properties only.</summary>
    public IDriverValues BindDrivers(Action apply) {
        ArgumentNullException.ThrowIfNull(apply);
        if (Model == null)
            throw new InvalidOperationException("Modifier model is not attached yet.");
        if (Wrapper != null) {
            var values = Element.Surface.Drivers.Bind(Model, DriverSlots, Element, Layer, apply, out var handle);
            (_driverHandles ??= []).Add(handle);
            return values;
        }
        var deferred = new DeferredDriverValues(apply);
        (_deferredBindings ??= []).Add(deferred);
        return deferred;
    }

    public IDriverValues BindProperty(string slotId, Func<double> getBase, AvaloniaObject target, AvaloniaProperty<double> property) {
        IDriverValues? values = null;
        values = BindDrivers(() => target.SetValue(property, values!.GetNumber(slotId, getBase())));
        return values;
    }

    public IDriverValues BindProperty(string slotId, Func<Vector> getBase, AvaloniaObject target, AvaloniaProperty<Vector> property) {
        IDriverValues? values = null;
        values = BindDrivers(() => target.SetValue(property, values!.GetVector(slotId, getBase())));
        return values;
    }

    public IDriverValues BindProperty(string slotId, Func<bool> getBase, AvaloniaObject target, AvaloniaProperty<bool> property) {
        IDriverValues? values = null;
        values = BindDrivers(() => target.SetValue(property, values!.GetBool(slotId, getBase())));
        return values;
    }

    public IDriverValues BindProperty(string slotId, Func<Color> getBase, AvaloniaObject target, AvaloniaProperty<Color> property) {
        IDriverValues? values = null;
        values = BindDrivers(() => target.SetValue(property, values!.GetColor(slotId, getBase())));
        return values;
    }

    public IDriverValues BindProperty(string slotId, Func<string> getBase, AvaloniaObject target, AvaloniaProperty<string> property) {
        IDriverValues? values = null;
        values = BindDrivers(() => target.SetValue(property, values!.GetString(slotId, getBase())));
        return values;
    }

    internal void FinalizeDriverBindings() {
        if (_deferredBindings == null || Model == null)
            return;
        foreach (var deferred in _deferredBindings) {
            var real = Element.Surface.Drivers.Bind(Model, DriverSlots, Element, Layer, deferred.Apply, out var handle);
            deferred.Attach(real);
            (_driverHandles ??= []).Add(handle);
        }
        _deferredBindings.Clear();
    }

    public event Action? PreviewPointerChanged {
        add {
            if (_ended || value == null)
                return;
            if (_previewPointerChanged == null)
                Element.Surface.Observe(this);
            _previewPointerChanged += value;
        }
        remove {
            if (value == null)
                return;
            _previewPointerChanged -= value;
            if (_previewPointerChanged == null)
                Element.Surface.Forget(this);
        }
    }

    public event Action<bool>? PausedChanged {
        add {
            if (_ended || value == null)
                return;
            if (_pausedChanged == null)
                Element.PausedChanged += OnElementPausedChanged;
            _pausedChanged += value;
        }
        remove {
            if (value == null)
                return;
            _pausedChanged -= value;
            if (_pausedChanged == null)
                Element.PausedChanged -= OnElementPausedChanged;
        }
    }

    public event Action? PointerChanged {
        add {
            if (_ended || value == null)
                return;
            if (_pointerChanged == null)
                Element.PointerChanged += OnElementPointerChanged;
            _pointerChanged += value;
        }
        remove {
            if (value == null)
                return;
            _pointerChanged -= value;
            if (_pointerChanged == null)
                Element.PointerChanged -= OnElementPointerChanged;
        }
    }

    public event Action<TimeSpan>? FrameTick {
        add {
            if (_ended || value == null)
                return;
            if (_frameTick == null)
                Element.FrameTick += OnElementFrameTick;
            _frameTick += value;
        }
        remove {
            if (value == null)
                return;
            _frameTick -= value;
            if (_frameTick == null)
                Element.FrameTick -= OnElementFrameTick;
        }
    }

    internal ModifierContext(ElementContext element, Control target) {
        Element = element;
        Target = target;
        Lifetime = _lifetime.Token;
    }

    internal void Retarget(Control target) {
        if (Target == target)
            return;
        Target = target;
        TargetChanged?.Invoke();
    }

    internal void PreviewPointer(bool over) {
        if (IsPreviewPointerOver == over)
            return;
        IsPreviewPointerOver = over;
        _previewPointerChanged?.Invoke();
        Element.InvalidatePresentation();
    }

    void OnElementPausedChanged(bool paused) => _pausedChanged?.Invoke(paused);
    void OnElementPointerChanged() {
        _pointerChanged?.Invoke();
        Element.InvalidatePresentation();
    }

    void OnElementFrameTick(TimeSpan delta) {
        _frameTick?.Invoke(delta);
        Element.InvalidatePresentation();
    }

    internal void End() {
        if (_ended)
            return;
        _ended = true;
        Element.Surface.Forget(this);
        _previewPointerChanged = null;
        if (_pausedChanged != null) {
            Element.PausedChanged -= OnElementPausedChanged;
            _pausedChanged = null;
        }
        if (_pointerChanged != null) {
            Element.PointerChanged -= OnElementPointerChanged;
            _pointerChanged = null;
        }
        if (_frameTick != null) {
            Element.FrameTick -= OnElementFrameTick;
            _frameTick = null;
        }
        _deferredBindings?.Clear();
        if (_driverHandles != null) {
            foreach (var handle in _driverHandles)
                handle.Dispose();
            _driverHandles.Clear();
        }
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    sealed class DeferredDriverValues(Action apply) : IDriverValues {
        IDriverValues? _inner;
        bool _suspended;

        internal Action Apply { get; } = apply;
        public bool HasDrivers => _inner?.HasDrivers ?? false;

        public bool Suspended {
            get => _inner?.Suspended ?? _suspended;
            set {
                _suspended = value;
                if (_inner != null)
                    _inner.Suspended = value;
            }
        }

        internal void Attach(IDriverValues inner) {
            _inner = inner;
            if (_suspended)
                inner.Suspended = true;
        }

        public double GetNumber(string slotId, double baseValue) =>
            _inner != null ? _inner.GetNumber(slotId, baseValue) : baseValue;
        public Vector GetVector(string slotId, Vector baseValue) =>
            _inner?.GetVector(slotId, baseValue) ?? baseValue;
        public bool GetBool(string slotId, bool baseValue) =>
            _inner != null ? _inner.GetBool(slotId, baseValue) : baseValue;
        public Color GetColor(string slotId, Color baseValue) =>
            _inner != null ? _inner.GetColor(slotId, baseValue) : baseValue;
        public string GetString(string slotId, string baseValue) =>
            _inner != null ? _inner.GetString(slotId, baseValue) : baseValue;
    }
}
