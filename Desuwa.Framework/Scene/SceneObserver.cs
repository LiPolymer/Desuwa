using System.Collections.Specialized;
using System.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Framework.Scene;

// Watch committed model values only. A burst of changes needs one notification;
// after a structural edit the next snapshot arms the new tree, not the old owners.
public sealed class SceneObserver(SceneDocument document, Action changed) : IDisposable {
    readonly List<INotifyPropertyChanged> _models = [];
    readonly List<INotifyCollectionChanged> _collections = [];
    bool _dirty;
    bool _rebuild = true;

    public void Arm() {
        _dirty = false;
        if (!_rebuild)
            return;
        Unsubscribe();
        document.VariableChanged += OnVariableChanged;
        WatchElement(document.Root);
        _rebuild = false;
    }

    void Watch(INotifyPropertyChanged model) {
        model.PropertyChanged += OnPropertyChanged;
        _models.Add(model);
    }

    void WatchCollection(INotifyCollectionChanged collection) {
        collection.CollectionChanged += OnCollectionChanged;
        _collections.Add(collection);
    }

    void WatchElement(Element element) {
        Watch(element);
        WatchCollection(element.Modifiers);
        foreach (var modifier in element.Modifiers)
            Watch(modifier);
        if (element is not IContainer container)
            return;
        Watch(container.Arrangement);
        var children = container.Children;
        WatchCollection(children);
        children.PlacementCreated += WatchPlacement;
        foreach (var (layout, placements) in children.Placements) {
            if (layout != container.Arrangement)
                Watch(layout);
            foreach (var value in placements.Values)
                Watch(value);
        }
        foreach (var child in children)
            WatchElement(child);
    }

    // Views resolve default placements lazily. Creation alone isn't an edit.
    void WatchPlacement(Placement placement) => Watch(placement);

    void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (sender is IContainer && (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(IContainer.Arrangement)))
            _rebuild = true;
        Changed();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        _rebuild = true;
        Changed();
    }

    void Changed() {
        if (_dirty)
            return;
        _dirty = true;
        changed();
    }

    void OnVariableChanged(Guid _) => Changed();

    void Unsubscribe() {
        document.VariableChanged -= OnVariableChanged;
        foreach (var model in _models)
            model.PropertyChanged -= OnPropertyChanged;
        foreach (var collection in _collections) {
            collection.CollectionChanged -= OnCollectionChanged;
            if (collection is ElementCollection children)
                children.PlacementCreated -= WatchPlacement;
        }
        _models.Clear();
        _collections.Clear();
    }

    public void Dispose() => Unsubscribe();
}
