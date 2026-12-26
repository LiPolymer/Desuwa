using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Runtime;

public sealed class ElementHost : Border, IDisposable {
    public static readonly AttachedProperty<ElementContext?> ContextProperty =
        AvaloniaProperty.RegisterAttached<ElementHost, Control, ElementContext?>("Context", inherits: true);

    readonly CancellationTokenSource _lifetime = new();
    Action? _unmount;
    Control? _view;
    ModifierChain? _chain;

    public event Action? RuntimesChanged;
    public object? GetRuntime(Modifier modifier) => _chain?.GetRuntime(modifier);
    public Control? GetLayer(Modifier modifier) => _chain?.GetLayer(modifier);
    internal void NotifyRuntimesChanged() => RuntimesChanged?.Invoke();
    internal ModifierChain Chain => _chain ?? throw new InvalidOperationException("组件尚未挂载。");

    public ElementContext Context { get; }
    public Control? View => _view;
    public static ElementContext? GetContext(Control target) => target.GetValue(ContextProperty);

    internal ElementHost(SceneSurface surface, Element element, ElementContext? parent) {
        var entry = surface.Session.Registry[element];
        var mount = surface.Session.IsPreview ? entry.PreviewFactory
            : entry.ViewFactory ?? throw new InvalidOperationException($"No view registered for '{entry.Id}'.");
        Context = new ElementContext(surface, this, element, parent, _lifetime.Token);
        SetValue(ContextProperty, Context);
        surface.Register(Context);
        IsEnabled = element.IsEnabled;
        // Disabled and private elements must never start a view, service or modifier in a preview.
        if (mount == null || surface.Session.IsPreview && !element.IsEnabled) {
            IsVisible = false;
            return;
        }
        IsVisible = element.IsEnabled;
        element.PropertyChanged += OnElementChanged;
        try {
            mount(this);
        } catch {
            Dispose();
            throw;
        }
    }

    internal void Mount<T>(Func<T, ElementContext, Control> factory) where T : Element {
        var element = (T)Context.Element;
        var view = _view = factory(element, Context);
        // A wrapper move briefly detaches the view. Keep the context stable so
        // nested ArrangementHosts don't release and recreate their child hosts.
        view.SetValue(ContextProperty, Context);
        _chain = new ModifierChain(this, view);
        _chain.Start();
        if (view is IElementView<T> lifecycle) {
            _unmount = lifecycle.Unmount;
            lifecycle.Mount(element, Context);
        }
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(Element.IsEnabled)) {
            var enabled = Context.Element.IsEnabled;
            IsEnabled = enabled;
            IsVisible = enabled;
            Context.SetEnabled(enabled);
        }
        Context.InvalidatePresentation();
    }

    public void Dispose() {
        if (_lifetime.IsCancellationRequested)
            return;
        Context.Surface.Unregister(Context);
        Context.Element.PropertyChanged -= OnElementChanged;
        try {
            _chain?.Dispose();
            Context.End();
            _lifetime.Cancel();
            _unmount?.Invoke();
        } finally {
            _unmount = null;
            Child = null;
            _view?.ClearValue(ContextProperty);
            _view = null;
            _chain = null;
            RuntimesChanged = null;
            ClearValue(ContextProperty);
            _lifetime.Dispose();
        }
    }
}
