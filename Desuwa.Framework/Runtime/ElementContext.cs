using Avalonia;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Runtime;

public sealed class ElementContext {
    Action<bool>? _pausedChanged;
    Action? _pointerChanged;
    Action<TimeSpan>? _frameTick;
    bool _ended;

    internal SceneSurface Surface { get; }
    public Element Element { get; }
    public ElementContext? Parent { get; }
    public CancellationToken Lifetime { get; }
    public string? DisplayName => Surface.DisplayName;
    public IServiceProvider Services => Surface.Session.Services;
    public bool IsPaused => Surface.IsPaused;
    public Point? PointerPosition => Surface.PointerPosition;
    public Point? NormalizedPointer => Surface.NormalizedPointer;

    public event Action<bool>? PausedChanged {
        add {
            if (_ended || value == null)
                return;
            if (_pausedChanged == null)
                Surface.PausedChanged += OnSurfacePausedChanged;
            _pausedChanged += value;
        }
        remove {
            if (value == null)
                return;
            _pausedChanged -= value;
            if (_pausedChanged == null)
                Surface.PausedChanged -= OnSurfacePausedChanged;
        }
    }

    public event Action? PointerChanged {
        add {
            if (_ended || value == null)
                return;
            if (_pointerChanged == null)
                Surface.PointerChanged += OnSurfacePointerChanged;
            _pointerChanged += value;
        }
        remove {
            if (value == null)
                return;
            _pointerChanged -= value;
            if (_pointerChanged == null)
                Surface.PointerChanged -= OnSurfacePointerChanged;
        }
    }

    public event Action<TimeSpan>? FrameTick {
        add {
            if (_ended || value == null)
                return;
            if (_frameTick == null)
                Surface.FrameTick += OnSurfaceFrameTick;
            _frameTick += value;
        }
        remove {
            if (value == null)
                return;
            _frameTick -= value;
            if (_frameTick == null)
                Surface.FrameTick -= OnSurfaceFrameTick;
        }
    }

    internal ElementContext(SceneSurface surface, Element element, ElementContext? parent, CancellationToken lifetime) {
        Surface = surface;
        Element = element;
        Parent = parent;
        Lifetime = lifetime;
    }

    public ElementContext? Find(Guid id) => Lifetime.IsCancellationRequested ? null : Surface.Find(id);

    void OnSurfacePausedChanged(bool paused) => _pausedChanged?.Invoke(paused);
    void OnSurfacePointerChanged() => _pointerChanged?.Invoke();
    void OnSurfaceFrameTick(TimeSpan delta) => _frameTick?.Invoke(delta);

    internal void End() {
        if (_ended)
            return;
        _ended = true;
        if (_pausedChanged != null) {
            Surface.PausedChanged -= OnSurfacePausedChanged;
            _pausedChanged = null;
        }
        if (_pointerChanged != null) {
            Surface.PointerChanged -= OnSurfacePointerChanged;
            _pointerChanged = null;
        }
        if (_frameTick != null) {
            Surface.FrameTick -= OnSurfaceFrameTick;
            _frameTick = null;
        }
    }
}
