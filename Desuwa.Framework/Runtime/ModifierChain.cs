using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Runtime;

internal sealed class ModifierChain(ElementHost host, Control view) : IDisposable {
    readonly Dictionary<Modifier, ModifierMount?> _mounts = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<PrefabModifier, Expansion> _links = new(ReferenceEqualityComparer.Instance);
    readonly List<Modifier> _effective = [];
    readonly HashSet<Type> _occupied = [];
    ModifierCollection Models => host.Context.Element.Modifiers;
    ElementContext Context => host.Context;
    PluginRegistry Registry => host.Context.Surface.Registry;
    IPrefabResolver? _resolver;
    Preview? _preview;

    // Project the editor stack into this display only. Neither collection changes ownership.
    internal IDisposable PreviewStack(IReadOnlyList<Modifier> originals, ModifierCollection draft, DriverEngine scope) {
        if (_preview != null || originals.Count == 0 || originals.Any(m => m.Owner != Context.Element))
            throw new InvalidOperationException("修饰器来源已更改或正在预览。");
        var preview = _preview = new Preview(this, originals, draft, scope);
        try {
            preview.Start();
            return preview;
        } catch {
            preview.Dispose();
            throw;
        }
    }

    sealed class Preview(ModifierChain chain, IReadOnlyList<Modifier> originals, ModifierCollection draft,
        DriverEngine scope) : IDisposable {
        readonly List<Modifier> _members = [];

        internal void Start() {
            draft.CollectionChanged += Changed;
            Sync();
        }

        void Changed(object? sender, NotifyCollectionChangedEventArgs args) => Sync();

        void Sync() {
            var drivers = chain.Context.Surface.Drivers;
            drivers.UnregisterMembers(_members);
            foreach (var member in _members)
                if (!draft.Contains(member)) chain.Untrack(member);
            _members.Clear();
            foreach (var member in draft) {
                if (!chain._mounts.ContainsKey(member)) chain.Track(member);
                _members.Add(member);
            }
            drivers.RegisterMembers(_members, scope);
            chain.Reconcile();
        }

        internal IEnumerable<Modifier> Project() {
            foreach (var model in chain.Models) {
                if (!originals.Contains(model)) {
                    yield return model;
                    continue;
                }
                if (model is PrefabModifier link) {
                    var expansion = chain._links[link];
                    foreach (var member in expansion.Members) chain.Deactivate(member);
                    expansion.SetActive(false);
                } else chain.Deactivate(model);
                if (model == originals[0])
                    foreach (var member in _members) yield return member;
            }
        }

        internal void Detach() {
            draft.CollectionChanged -= Changed;
            chain.Context.Surface.Drivers.UnregisterMembers(_members);
            foreach (var member in _members) chain.Untrack(member);
            chain._preview = null;
        }

        public void Dispose() {
            if (chain._preview != this) return;
            Detach();
            chain.Reconcile();
        }
    }

    // One expansion per instance and surface. Reorders only retarget wrappers, preserving runtime state.
    sealed class Expansion(ModifierChain chain, PrefabModifier instance) {
        ModifierPrefabDocument? _definition;
        DriverEngine? _scope;
        IDisposable? _binding;
        readonly List<(ExposedParameter Parameter, string Slot)> _targets = [];
        internal bool Resolved => _definition != null;
        internal IReadOnlyList<Modifier> Members => _definition?.Modifiers ?? [];

        internal void Changed() {
            Reload();
            chain.Reconcile();
        }

        internal void Reload() {
            Clear();
            if (!instance.IsEnabled) return;
            try {
                _definition = ModifierPrefabs.Expand(instance, chain.Registry, chain._resolver, strict: false);
                foreach (var parameter in _definition.ResolveParameters(chain.Registry))
                    if (parameter.Drivable) _targets.Add((parameter, PrefabParameters.SlotIdFor(parameter.Id)));
            } catch (Exception ex) when (ex is InvalidOperationException or JsonException) {
                // Missing or incompatible definitions remain linked and can recover on the next library change.
                _definition = null;
                _targets.Clear();
                return;
            }
            foreach (var member in Members) {
                member.Owner = chain.Context.Element;
                member.PropertyChanged += chain.OnChanged;
                chain._mounts.Add(member, null);
            }
        }

        // Bind the actual instance, not copies of its drivers: editor previews, bypass and
        // variable demand must address the same model and operation IDs as the document.
        internal void SetActive(bool active) {
            var context = chain.Context;
            var drivers = context.Surface.Drivers;
            if (!active) {
                _binding?.Dispose();
                _binding = null;
                if (_scope != null) {
                    drivers.UnregisterMembers(Members);
                    _scope.Dispose();
                    _scope = null;
                }
                return;
            }
            if (_scope == null && _definition is { Variables.Count: > 0 }) {
                _scope = new DriverEngine(context.Surface, _definition.Variables);
                drivers.RegisterMembers(Members, _scope);
            }
            if (_binding != null || _targets.Count == 0) return;

            var slots = new Dictionary<string, DriverSlot>(StringComparer.Ordinal);
            foreach (var (parameter, slot) in _targets) {
                var input = PrefabParameters.CreateParameterSlot(parameter.Descriptor);
                // Both the variable base and fields of its operations are inputs to the local DAG.
                if (_scope is { } scope && parameter.Source.Variable is { } variable)
                    input = input with { Active = _ => scope.Demands(variable.Id) };
                slots.Add(slot, input);
            }
            drivers.Bind(instance, slots, context, context.Host, Apply, out _binding, inputScope: _scope);
        }

        void Apply(IDriverValues values) {
            foreach (var (parameter, slot) in _targets) {
                var value = PrefabParameters.Sample(values, slot, parameter.DefaultValue.Signal);
                var source = parameter.Source;
                var current = source.Model is SceneVariable variable ? variable.Value : source.Field!.ReadSignal(source.Model);
                if (current != value) parameter.Apply(value);
            }
        }

        internal void Clear() {
            SetActive(false);
            _targets.Clear();
            foreach (var member in Members) {
                member.PropertyChanged -= chain.OnChanged;
                chain._mounts.Remove(member, out var mount);
                mount?.Dispose();
                member.Owner = null;
            }
            _definition = null;
        }
    }

    internal Dictionary<Modifier, ModifierMount?>.KeyCollection TrackedModifiers => _mounts.Keys;
    internal IEnumerable<PrefabModifier> UnresolvedPrefabs {
        get {
            foreach (var (instance, expansion) in _links)
                if (instance.IsEnabled && !expansion.Resolved) yield return instance;
        }
    }

    internal object? GetRuntime(Modifier model) => _mounts.GetValueOrDefault(model)?.Runtime;
    internal Control? GetLayer(Modifier model) => _mounts.GetValueOrDefault(model)?.Context.Layer;

    internal void Start() {
        Models.CollectionChanged += OnCollectionChanged;
        foreach (var model in Models) Track(model);
        Reconcile();
    }

    void Track(Modifier model) {
        model.PropertyChanged += OnChanged;
        if (model is not PrefabModifier link) {
            _mounts.Add(model, null);
            return;
        }
        if (_links.Count == 0) {
            _resolver = host.Context.Services.Get<IPrefabResolver>();
            if (_resolver != null) _resolver.PrefabChanged += OnDefinitionChanged;
        }
        var expansion = new Expansion(this, link);
        _links.Add(link, expansion);
        expansion.Reload();
    }

    void Untrack(Modifier model) {
        model.PropertyChanged -= OnChanged;
        if (model is PrefabModifier link) {
            var expansion = _links[link];
            expansion.Clear();
            _links.Remove(link);
            if (_links.Count == 0 && _resolver != null) _resolver.PrefabChanged -= OnDefinitionChanged;
        } else {
            _mounts.Remove(model, out var mount);
            mount?.Dispose();
        }
    }

    void OnDefinitionChanged(Guid id) {
        bool changed = false;
        foreach (var (link, expansion) in _links) {
            if (link.PrefabId != id) continue;
            expansion.Reload();
            changed = true;
        }
        if (changed) Reconcile();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) {
        _preview?.Detach();
        if (args.Action == NotifyCollectionChangedAction.Reset) {
            Clear();
            foreach (var model in Models) Track(model);
        } else if (args.Action != NotifyCollectionChangedAction.Move) {
            if (args.OldItems != null)
                foreach (Modifier old in args.OldItems) Untrack(old);
            if (args.NewItems != null)
                foreach (Modifier added in args.NewItems) Track(added);
        }
        Reconcile();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (sender is PrefabModifier link)
            _links[link].Changed();
        else if (e.PropertyName == nameof(Modifier.IsEnabled))
            Reconcile();
        else {
            _mounts[(Modifier)sender!]?.Update();
            host.Context.InvalidatePresentation();
        }
    }

    void Deactivate(Modifier model) {
        if (_mounts[model] is not { } mount) return;
        _mounts[model] = null;
        mount.Dispose();
    }

    void Reconcile() {
        var context = host.Context;
        var registry = Registry;
        var models = _effective;
        models.Clear();
        _occupied.Clear();
        foreach (var model in _preview?.Project() ?? Models) {
            if (model is PrefabModifier link) {
                var expansion = _links[link];
                var members = expansion.Members;
                var issue = ModifierPrefabs.Claim(context.Element, members, registry, _occupied, adding: false);
                bool active = false;
                foreach (var member in members) {
                    if (issue == null && member.IsEnabled) {
                        active = true;
                        models.Add(member);
                    } else Deactivate(member);
                }
                expansion.SetActive(active);
            } else {
                var entry = registry[model];
                if (model.IsEnabled && PluginRegistry.HostIssue(context.Element, entry) == null &&
                    (!entry.SingleModifier || _occupied.Add(entry.ModelType))) models.Add(model);
                else Deactivate(model);
            }
        }
        Control inner = view;
        // Disconnect changed edges before attaching any new children, including on swaps.
        for (int i = models.Count - 1; i >= 0; i--) {
            var model = models[i];
            var entry = registry[model];
            if (entry.MountModifier == null) continue;
            var mount = _mounts[model] ??= entry.MountModifier(model, new ModifierContext(context, inner));
            mount.Context.Retarget(inner);
            if (mount.Wrapper is not { } wrapper) continue;
            if (mount.Input is { } input && input.Child != inner) input.Child = null;
            inner = wrapper;
        }
        if (host.Child != inner) host.Child = null;
        for (int i = models.Count - 1; i >= 0; i--) {
            if (_mounts[models[i]] is { Input: { Child: null } input } mount)
                input.Child = mount.Context.Target;
        }
        host.Child ??= inner;
        host.NotifyRuntimesChanged();
        context.InvalidatePresentation();
    }

    void Clear() {
        foreach (var link in _links.Keys.ToArray()) Untrack(link);
        foreach (var (model, mount) in _mounts) {
            model.PropertyChanged -= OnChanged;
            mount?.Dispose();
        }
        _mounts.Clear();
        _effective.Clear();
    }

    public void Dispose() {
        Models.CollectionChanged -= OnCollectionChanged;
        _preview?.Detach();
        Clear();
    }
}
