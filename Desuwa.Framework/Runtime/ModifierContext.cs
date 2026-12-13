using Avalonia.Controls;

namespace Desuwa.Framework.Runtime;

public sealed class ModifierContext {
    readonly CancellationTokenSource _lifetime = new();
    public ElementContext Element { get; }
    public CancellationToken Lifetime { get; }
    public Control Target { get; private set; }
    public event Action? TargetChanged;
    public bool IsPreviewPointerOver { get; private set; }
    internal Control Layer => Wrapper ?? Target;
    internal Decorator? Wrapper { get; set; }
    Action? _previewPointerChanged;
    public event Action? PreviewPointerChanged {
        add {
            if (_previewPointerChanged == null)
                Element.Surface.Observe(this);
            _previewPointerChanged += value;
        }
        remove {
            _previewPointerChanged -= value;
            if (_previewPointerChanged == null)
                Element.Surface.Forget(this);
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
    }

    internal void End() {
        Element.Surface.Forget(this);
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
