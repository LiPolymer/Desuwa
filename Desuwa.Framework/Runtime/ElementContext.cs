using Avalonia;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public sealed class ElementContext {
    Action<bool>? _pausedChanged;
    Action? _pointerChanged;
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
    public Point? PointerPosition => Surface.PointerPosition;
    public Point? NormalizedPointer => Surface.NormalizedPointer;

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
        PresentationInvalidated = null;
        _pointerChanged = null;
        _frameTick = null;
        UpdateSurfaceSubscriptions();
    }
}
