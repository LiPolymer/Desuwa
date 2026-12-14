using Avalonia;
using Avalonia.Controls;

namespace Desuwa.Framework.Runtime;

public sealed class ModifierContext {
    readonly CancellationTokenSource _lifetime = new();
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
    internal Control Layer => Wrapper ?? Target;
    internal Decorator? Wrapper { get; set; }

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
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
