using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

// Handles stay in overlay DIPs; the outline follows the actual transformed decorator.
internal abstract class InsetGizmo<T, TRuntime> : Canvas, IGizmo<T>
    where T : Modifier where TRuntime : Decorator, IModifierRuntime<T> {
    protected T Target { get; private set; } = null!;
    protected TRuntime Runtime { get; private set; } = null!;
    protected GizmoContext Context { get; private set; } = null!;
    protected IBrush Accent { get; private set; } = null!;
    Outline _outline = null!;

    public void Mount(T target, GizmoContext context) {
        if (context.Host.GetRuntime(target) is not TRuntime runtime)
            return;
        Context = context;
        Target = target;
        Runtime = runtime;
        Accent = Brush("AccentFillColorDefaultBrush", MediaBrushes.DodgerBlue);
        _outline = new Outline(Accent) { IsHitTestVisible = false, RenderTransformOrigin = RelativePoint.TopLeft };
        Children.Add(_outline);
        CreateHandles();
        context.Visual = this;
        context.BeginGesture = BeginGesture;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnChanged;
        runtime.LayoutUpdated += OnLayoutUpdated;
        Refresh();
    }

    public void Unmount() {
        if (Context == null)
            return;
        Runtime.LayoutUpdated -= OnLayoutUpdated;
        Target.PropertyChanged -= OnChanged;
        Context.GeometryChanged -= Refresh;
        Context.BeginGesture = null;
        Context.Visual = null;
        DisposeHandles();
    }

    protected IBrush Brush(string key, IBrush fallback) =>
        Context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    protected abstract void CreateHandles();
    protected abstract void UpdateHandles();
    protected virtual void DisposeHandles() { }
    protected abstract IGizmoGesture? BeginGesture(GizmoPointer pointer);

    void OnChanged(object? sender, PropertyChangedEventArgs args) => UpdateHandles();

    void Refresh() {
        Width = Context.OverlaySize.Width;
        Height = Context.OverlaySize.Height;
        _outline.Width = Context.TargetSize.Width;
        _outline.Height = Context.TargetSize.Height;
        _outline.Transform.Matrix = Context.LocalToOverlay;
        UpdateOutline();
        UpdateHandles();
    }

    // Child bounds can change even when the wrapper's size and transform are unchanged.
    void OnLayoutUpdated(object? sender, EventArgs args) => UpdateOutline();

    void UpdateOutline() {
        var inner = Runtime.Child?.Bounds ?? default;
        if (_outline.Inner == inner)
            return;
        _outline.Inner = inner;
        _outline.InvalidateVisual();
    }

    sealed class Outline : Control {
        readonly Pen _outer;
        readonly Pen _outerContrast = new(new SolidColorBrush(Colors.White, 0.55), 2, DashStyle.Dash);
        readonly Pen _inner;
        readonly Pen _contrast = new(new SolidColorBrush(Colors.White, 0.75), 2.5);
        internal MatrixTransform Transform { get; } = new();
        internal Rect Inner { get; set; }

        internal Outline(IBrush accent) {
            RenderTransform = Transform;
            _outer = new Pen(accent, 1, DashStyle.Dash);
            _inner = new Pen(accent, 1.5);
        }

        public override void Render(DrawingContext context) {
            var outer = new Rect(Bounds.Size);
            var inner = outer.Intersect(Inner);
            using (context.PushOpacity(0.14)) {
                context.FillRectangle(_inner.Brush!, new Rect(0, 0, outer.Width, inner.Top));
                context.FillRectangle(_inner.Brush!, new Rect(0, inner.Bottom, outer.Width, outer.Height - inner.Bottom));
                context.FillRectangle(_inner.Brush!, new Rect(0, inner.Top, inner.Left, inner.Height));
                context.FillRectangle(_inner.Brush!, new Rect(inner.Right, inner.Top, outer.Width - inner.Right, inner.Height));
            }
            context.DrawRectangle(null, _outerContrast, outer);
            context.DrawRectangle(null, _outer, outer);
            context.DrawRectangle(null, _contrast, inner);
            context.DrawRectangle(null, _inner, inner);
        }
    }
}
