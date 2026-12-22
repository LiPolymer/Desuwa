using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Elements;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Framework.Runtime;

// Per display: the viewport can be smaller than the arranged panel's scroll extent.
public interface IArrangementViewport {
    Size MeasureConstraint { get; }
    Size ViewportSize { get; }
    bool CanScroll { get; }
}

public sealed class ArrangementHost : Decorator {
    public IArrangementViewport? Viewport { get; init; }

    // Switching layouts moves the existing child views to a different panel.
    readonly Dictionary<Element, ElementHost> _hosts = new(ReferenceEqualityComparer.Instance);
    ElementContext? _context;
    IArrangementPresenter? _presenter;
    CancellationTokenRegistration _lifetime;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property != ElementHost.ContextProperty)
            return;
        Unmount();
        if (ElementHost.GetContext(this) is not { Element: IContainer container } context || context.Lifetime.IsCancellationRequested)
            return;
        _context = context;
        try {
            MountPresenter(context, container);
            container.Children.CollectionChanged += OnChildrenChanged;
            context.Element.PropertyChanged += OnElementChanged;
            _lifetime = context.Lifetime.Register(Unmount);
        } catch {
            Unmount();
            throw;
        }
    }

    void Unmount() {
        if (_context is not { } context)
            return;
        _context = null;
        _lifetime.Dispose();
        _lifetime = default;
        context.Element.PropertyChanged -= OnElementChanged;
        ((IContainer)context.Element).Children.CollectionChanged -= OnChildrenChanged;
        ReleasePresenter();
        foreach (var host in _hosts.Values)
            host.Dispose();
        _hosts.Clear();
    }

    void MountPresenter(ElementContext context, IContainer container) {
        var arrangement = container.Arrangement;
        _presenter = context.Surface.Session.Registry[arrangement.GetType()].CreatePresenter(arrangement, context);
        Reconcile(context, container.Children);
        Child = _presenter.Panel;
    }

    void ReleasePresenter() {
        if (_presenter is not { } presenter)
            return;
        _presenter = null;
        Child = null;
        foreach (ElementHost host in presenter.Panel.Children)
            presenter.Detach(host);
        presenter.Panel.Children.Clear();
        presenter.Dispose();
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName != nameof(IContainer.Arrangement) || _context is not { Element: IContainer container } context)
            return;
        try {
            ReleasePresenter();
            MountPresenter(context, container);
        } catch {
            Unmount();
            throw;
        }
    }

    void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        var context = _context!;
        if (e.Action == NotifyCollectionChangedAction.Move)
            _presenter!.Panel.Children.Move(e.OldStartingIndex, e.NewStartingIndex);
        else
            Reconcile(context, (ElementCollection)sender!);
        context.Surface.NotifyChildrenChanged();
    }

    void Reconcile(ElementContext context, ElementCollection items) {
        var presenter = _presenter!;
        var controls = presenter.Panel.Children;
        for (int i = controls.Count - 1; i >= 0; i--) {
            var host = (ElementHost)controls[i];
            var element = host.Context.Element;
            if (ReferenceEquals(element.Parent, context.Element))
                continue;
            presenter.Detach(host);
            controls.RemoveAt(i);
            _hosts.Remove(element);
            host.Dispose();
        }
        for (int i = 0; i < items.Count; i++) {
            var element = items[i];
            if (!_hosts.TryGetValue(element, out var host)) {
                host = new ElementHost(context.Surface, element, context);
                _hosts.Add(element, host);
            }
            if (host.Parent == null) {
                presenter.Attach(host);
                controls.Insert(i, host);
            }
        }
    }
}
