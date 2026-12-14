using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Runtime;

internal sealed class ModifierChain(ElementHost host, Control view) : IDisposable {
    readonly Dictionary<Modifier, ModifierMount?> _mounts = new(ReferenceEqualityComparer.Instance);
    ModifierCollection Models => host.Context.Element.Modifiers;

    internal object? GetRuntime(Modifier model) => _mounts.GetValueOrDefault(model)?.Runtime;
    internal Control? GetLayer(Modifier model) => _mounts.GetValueOrDefault(model)?.Context.Layer;

    internal void Start() {
        Models.CollectionChanged += OnCollectionChanged;
        foreach (var model in Models)
            Track(model);
        Reconcile();
    }

    void Track(Modifier model) {
        _mounts.Add(model, null);
        model.PropertyChanged += OnChanged;
    }

    void Untrack(Modifier model) {
        model.PropertyChanged -= OnChanged;
        _mounts.Remove(model, out var mount);
        mount?.Dispose();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) {
        if (args.Action == NotifyCollectionChangedAction.Reset) {
            Clear();
        } else if (args.Action != NotifyCollectionChangedAction.Move) {
            if (args.OldItems != null)
                foreach (Modifier old in args.OldItems)
                    Untrack(old);
            if (args.NewItems != null)
                foreach (Modifier added in args.NewItems)
                    Track(added);
        }
        Reconcile();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(Modifier.IsEnabled))
            Reconcile();
        else {
            _mounts[(Modifier)sender!]?.Update();
            host.Context.InvalidatePresentation();
        }
    }

    void Reconcile() {
        var context = host.Context;
        var registry = context.Surface.Session.Registry;
        var models = Models;
        Control inner = view;
        // Break only edges whose child changes. The second pass must never see
        // a new child still attached to its old parent (including on a swap).
        for (int i = models.Count - 1; i >= 0; i--) {
            var model = models[i];
            var entry = registry[model.GetType()];
            var mount = _mounts[model];
            if (!model.IsEnabled || entry.MountModifier == null || registry.ModifierIssue(context.Element, entry, model) != null) {
                if (mount != null) {
                    _mounts[model] = null;
                    mount.Dispose();
                }
                continue;
            }
            mount ??= _mounts[model] = entry.MountModifier(model, new ModifierContext(context, inner));
            mount.Context.Retarget(inner);
            if (mount.Wrapper is not { } wrapper)
                continue;
            if (mount.Input is { } input && input.Child != inner)
                input.Child = null;
            inner = wrapper;
        }
        if (host.Child != inner)
            host.Child = null;
        for (int i = models.Count - 1; i >= 0; i--) {
            if (_mounts[models[i]] is { Input: { Child: null } input } mount)
                input.Child = mount.Context.Target;
        }
        host.Child ??= inner;
        host.NotifyRuntimesChanged();
        context.InvalidatePresentation();
    }

    void Clear() {
        foreach (var (model, mount) in _mounts) {
            model.PropertyChanged -= OnChanged;
            mount?.Dispose();
        }
        _mounts.Clear();
    }

    public void Dispose() {
        Models.CollectionChanged -= OnCollectionChanged;
        Clear();
    }
}
