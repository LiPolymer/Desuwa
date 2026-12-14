using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;

namespace Desuwa.Framework.Runtime;

// Keep the live child in layout and hit testing. A filter replaces only its paint,
// replaying the recorded drawing commands at the destination's actual transform/DPI.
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
            _observed.PresentationInvalidated -= InvalidateVisual;
            LayoutUpdated -= OnLayoutUpdated;
        }
        _observed = context;
        if (_observed != null) {
            _observed.PresentationInvalidated += InvalidateVisual;
            LayoutUpdated += OnLayoutUpdated;
        }
        Input.Opacity = context == null ? 1 : 0;
        InvalidateVisual();
    }

    void OnLayoutUpdated(object? sender, EventArgs e) => InvalidateVisual();

    public sealed override void Render(DrawingContext context) {
        if (_observed == null || Input.Child is not { } child || child.Bounds.Width <= 0 || child.Bounds.Height <= 0)
            return;
        _brush.Visual = child;
        var content = ((ISceneBrush)_brush).CreateContent();
        _brush.Visual = null;
        if (content == null)
            return;
        using var offset = context.PushTransform(Matrix.CreateTranslation(child.Bounds.X, child.Bounds.Y));
        context.Custom(CreateFilter(content));
    }

    // The draw operation owns the immutable recording until Avalonia releases it.
    protected abstract ICustomDrawOperation CreateFilter(ISceneBrushContent content);
}
