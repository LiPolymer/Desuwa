using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Framework.Scene;

// Watch committed model values only. A burst of changes needs one notification;
// after a structural edit the next snapshot arms the new tree, not the old owners.
public sealed class SceneObserver(SceneDocument document, Action changed) : IDisposable {
    internal PropertyChangingEventHandler? BeforePropertyChange { get; init; }
    internal Action<INotifyCollectionChanged>? BeforeCollectionChange { get; init; }

    readonly List<ObservableObject> _models = [];
    readonly List<INotifyCollectionChanged> _collections = [];
    bool _dirty;
    bool _rebuild = true;

    public void Arm() {
        _dirty = false;
        if (!_rebuild)
            return;
        Unsubscribe();
        Watch(document);
        WatchCollection(document.Variables);
        foreach (var variable in document.Variables)
            Watch(variable);
        WatchElement(document.Root);
        foreach (var output in document.Board.Outputs) Watch(output);
        foreach (var block in document.Board.Detached) {
            if (block.Model is Element element) WatchElement(element);
            else Watch(block.Model);
            foreach (var placement in block.Placements) Watch(placement.Value);
        }
        _rebuild = false;
    }

    void Watch(ObservableObject model) {
        if (BeforePropertyChange != null)
            model.PropertyChanging += BeforePropertyChange;
        model.PropertyChanged += OnPropertyChanged;
        if (model is ModelNode owner) {
            owner.ChildChanged += Changed;
            owner.Drivers.Changing += BeforePropertyChange;
            owner.Drivers.Changed += Changed;
        }
        _models.Add(model);
    }

    void WatchCollection<T>(OwnedCollection<T> collection) where T : class {
        if (BeforeCollectionChange != null)
            collection.Changing += BeforeCollectionChange;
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
        if (sender == document && e.PropertyName == nameof(SceneDocument.Board) ||
            sender is IContainer && (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(IContainer.Arrangement)))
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

    void Unsubscribe() {
        foreach (var model in _models) {
            if (BeforePropertyChange != null)
                model.PropertyChanging -= BeforePropertyChange;
            model.PropertyChanged -= OnPropertyChanged;
            if (model is ModelNode owner) {
                owner.ChildChanged -= Changed;
                owner.Drivers.Changing -= BeforePropertyChange;
                owner.Drivers.Changed -= Changed;
            }
        }
        foreach (var collection in _collections) {
            collection.CollectionChanged -= OnCollectionChanged;
            if (collection is ElementCollection children) {
                children.PlacementCreated -= WatchPlacement;
                children.Changing -= BeforeCollectionChange;
            } else if (collection is ModifierCollection modifiers) {
                modifiers.Changing -= BeforeCollectionChange;
            } else if (collection is VariableCollection variables) {
                variables.Changing -= BeforeCollectionChange;
            }
        }
        _models.Clear();
        _collections.Clear();
    }

    public void Dispose() => Unsubscribe();
}
