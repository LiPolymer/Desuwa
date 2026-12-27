using Avalonia;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public sealed class ElementContext : IRuntimeContext, IDriverBindingContext {
    List<IDisposable>? _driverBindings;
    Action<bool>? _pausedChanged;
    Action? _pointerChanged;
    Action? _presentationChanged;
    Action<TimeSpan>? _frameTick;
    bool _selfEnabled;
    bool _isPaused;
    bool _pointerAttached;
    bool _frameTickAttached;
    bool _ended;

    internal SceneSurface Surface { get; }
    public ElementHost Host { get; }
    public Element Element { get; }
    public ElementContext? Parent { get; }
    public CancellationToken Lifetime { get; }
    public string? DisplayName => Surface.DisplayName;
    public ScenePurpose Purpose => Surface.Session.Purpose;
    public IServiceProvider Services => Surface.Session.Services;
    public bool IsPaused => _isPaused;
    public SceneClock Clock => Surface.Session.Clock;
    public bool IsExplicitlyPaused => Surface.IsExplicitlyPaused;
    public bool IsPresenting => !_ended && !_isPaused && Surface.IsPresenting;
    public double PresentationRate => Surface.Pacer.PresentationRate;

    public event Action? PresentationChanged {
        add {
            if (_ended || value == null)
                return;
            if (_presentationChanged == null)
                Surface.PresentationChanged += OnPresentationChanged;
            _presentationChanged += value;
        }
        remove {
            _presentationChanged -= value;
            if (_presentationChanged == null)
                Surface.PresentationChanged -= OnPresentationChanged;
        }
    }

    void OnPresentationChanged() => _presentationChanged?.Invoke();

    /// <summary>Request one paced update. Identical requests coalesce; pause or unmount cancels them.</summary>
    public void RequestFrame(Action callback) => Surface.Pacer.RequestFrame(this, callback);
    public void CancelFrame(Action callback) => Surface.Pacer.CancelFrame(this, callback);
    public Point? PointerPosition => Surface.PointerPosition;
    public Point? NormalizedPointer => Surface.NormalizedPointer;

    public Point? PointerPositionIn(Visual target) {
        ArgumentNullException.ThrowIfNull(target);
        return Surface.PointerPosition is { } point ? Surface.TranslatePoint(point, target) : null;
    }

    /// <summary>Bind this element's declared driver slots to an apply callback writing visual properties only.</summary>
    public IDriverValues BindDrivers(Action<IDriverValues> apply) {
        ArgumentNullException.ThrowIfNull(apply);
        var slots = Surface.Session.Registry[Element].GetDriverSlotMap();
        var values = Surface.Drivers.Bind(Element, slots, this, Host, apply, out var handle, isHostOwnedBorder: true);
        (_driverBindings ??= []).Add(handle);
        return values;
    }

    /// <summary>Bind dynamic driver slots for this element (for example, exposed prefab variables).</summary>
    public IDriverValues BindDrivers(IReadOnlyDictionary<string, DriverSlot> slots, Action<IDriverValues> apply, out IDisposable handle) {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(apply);
        return Surface.Drivers.Bind(Element, slots, this, Host, apply, out handle, isHostOwnedBorder: true);
    }

    /// <summary>Bind an arrangement, placement or owned child. Dispose the handle when the model leaves the view.</summary>
    public IDriverValues BindDrivers(IDrivable model, Action<IDriverValues> apply, out IDisposable handle, Visual? hoverLayer = null) {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(apply);
        var registry = Surface.Session.Registry;
        var entry = model is Placement
            ? (Element is IContainer c ? registry[c.Arrangement].Placement : null)
            : registry[model.GetType()];
        var slots = entry?.GetDriverSlotMap();
        return Surface.Drivers.Bind(model, slots, this, hoverLayer ?? Host, apply, out handle, isHostOwnedBorder: hoverLayer == null);
    }

    internal event Action? PresentationInvalidated;

    /// <summary>Notify enclosing filters after an event changes pixels without changing the scene model.</summary>
    public void InvalidatePresentation() {
        for (ElementContext? node = this; node != null; node = node.Parent)
            node.PresentationInvalidated?.Invoke();
    }

    public event Action<bool>? PausedChanged {
        add {
            if (_ended || value == null)
                return;
            _pausedChanged += value;
        }
        remove {
            if (value != null)
                _pausedChanged -= value;
        }
    }

    public event Action? PointerChanged {
        add {
            if (_ended || value == null)
                return;
            _pointerChanged += value;
            UpdateSurfaceSubscriptions();
        }
        remove {
            if (value == null)
                return;
            _pointerChanged -= value;
            UpdateSurfaceSubscriptions();
        }
    }

    public event Action<TimeSpan>? FrameTick {
        add {
            if (_ended || value == null)
                return;
            _frameTick += value;
            UpdateSurfaceSubscriptions();
        }
        remove {
            if (value == null)
                return;
            _frameTick -= value;
            UpdateSurfaceSubscriptions();
        }
    }

    internal ElementContext(SceneSurface surface, ElementHost host, Element element, ElementContext? parent, CancellationToken lifetime) {
        Surface = surface;
        Host = host;
        Element = element;
        Parent = parent;
        Lifetime = lifetime;
        _selfEnabled = element.IsEnabled;
        _isPaused = (parent?.IsPaused ?? surface.IsPaused) || !_selfEnabled;

        if (parent != null)
            parent.PausedChanged += OnParentPausedChanged;
        else
            surface.PausedChanged += OnParentPausedChanged;
    }

    public ElementContext? Find(Guid id) => Lifetime.IsCancellationRequested ? null : Surface.Find(id);

    internal void SetEnabled(bool enabled) {
        if (_ended || _selfEnabled == enabled)
            return;
        _selfEnabled = enabled;
        RefreshPaused();
    }

    void OnParentPausedChanged(bool _) => RefreshPaused();

    void RefreshPaused() {
        bool next = (Parent?.IsPaused ?? Surface.IsPaused) || !_selfEnabled;
        if (_isPaused == next)
            return;
        _isPaused = next;
        UpdateSurfaceSubscriptions();
        _pausedChanged?.Invoke(next);
        if (next)
            Surface.Pacer.CancelFrame(this);
        OnPresentationChanged();
    }

    void UpdateSurfaceSubscriptions() {
        bool needPointer = !_ended && !_isPaused && _pointerChanged != null;
        if (needPointer && !_pointerAttached) {
            _pointerAttached = true;
            Surface.PointerChanged += OnSurfacePointerChanged;
        } else if (!needPointer && _pointerAttached) {
            _pointerAttached = false;
            Surface.PointerChanged -= OnSurfacePointerChanged;
        }

        bool needFrame = !_ended && !_isPaused && _frameTick != null;
        if (needFrame && !_frameTickAttached) {
            _frameTickAttached = true;
            Surface.FrameTick += OnSurfaceFrameTick;
        } else if (!needFrame && _frameTickAttached) {
            _frameTickAttached = false;
            Surface.FrameTick -= OnSurfaceFrameTick;
        }
    }

    void OnSurfacePointerChanged() => _pointerChanged?.Invoke();
    void OnSurfaceFrameTick(TimeSpan delta) => _frameTick?.Invoke(delta);

    internal void End() {
        if (_ended)
            return;
        _ended = true;
        if (Parent != null)
            Parent.PausedChanged -= OnParentPausedChanged;
        else
            Surface.PausedChanged -= OnParentPausedChanged;
        _pausedChanged = null;
        Surface.Pacer.CancelFrame(this);
        if (_presentationChanged != null)
            Surface.PresentationChanged -= OnPresentationChanged;
        _presentationChanged = null;
        PresentationInvalidated = null;
        _pointerChanged = null;
        _frameTick = null;
        if (_driverBindings != null) {
            foreach (var handle in _driverBindings)
                handle.Dispose();
            _driverBindings.Clear();
        }
        UpdateSurfaceSubscriptions();
    }
}
