using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desuwa.Framework.Runtime;

// Keep the live child in layout and hit testing. Only its paint is replaced.
public abstract class FilterLayer : Decorator {
    internal Decorator Input { get; } = new();
    readonly VisualBrush _brush = new();
    ElementContext? _observed;

    protected FilterLayer() {
        Child = Input;
    }

    protected void ObserveInput(ElementContext? context) {
        if (_observed == context)
            return;
        if (_observed != null) {
            _observed.PresentationInvalidated -= InvalidateInput;
            LayoutUpdated -= OnLayoutUpdated;
        }
        _observed = context;
        if (_observed != null) {
            _observed.PresentationInvalidated += InvalidateInput;
            LayoutUpdated += OnLayoutUpdated;
        }
        Input.Opacity = context == null ? 1 : 0;
        InvalidateInput();
    }

    void OnLayoutUpdated(object? sender, EventArgs e) => InvalidateInput();

    void InvalidateInput() {
        // VisualBrush records when its source changes, not when a descendant repaints.
        _brush.Visual = null;
        InvalidateVisual();
    }

    public sealed override void Render(DrawingContext context) {
        if (_observed == null || Input.Child is not { } child || child.Bounds.Width <= 0 || child.Bounds.Height <= 0)
            return;
        // Pass the brush through DrawingContext so Avalonia serializes mutable brushes,
        // pens and geometries for the compositor. CreateContent() is UI-thread-only.
        _brush.Visual = child;
        DrawFiltered(context, _brush, child.Bounds);
    }

    protected abstract void DrawFiltered(DrawingContext context, IBrush input, Rect bounds);
}
