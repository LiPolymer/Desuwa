using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

public sealed class OwnedRegistration : ModelRegistration<OwnedModel> {
    internal OwnedRegistration(string id, Type type, Func<OwnedModel> factory) : base(id, type, factory) { }

    /// <summary>Display label for exposing this owned model as a single composite value.</summary>
    public string? Label { get; internal set; }

    /// <summary>True when a composite value editor has been registered for this owned model in <c>Desuwa.Framework.Editing</c>.</summary>
    public bool IsEditable { get; internal set; }
}

public sealed class OwnedBuilder<T> : ModelBuilder<T, OwnedBuilder<T>> where T : OwnedModel {
    internal OwnedBuilder(OwnedRegistration entry) : base(entry) { }
    internal OwnedRegistration Registration => (OwnedRegistration)Entry;
}

internal enum ChildKind { Fixed, Slot, List }

internal sealed record ChildRegistration(string Key, Type ModelType, ChildKind Kind,
    Func<IDrivable, DriverStateContext, JsonNode?> Write, Action<IDrivable, DriverStateContext, JsonNode?> Read,
    Func<IDrivable, IEnumerable<OwnedModel>> Get, Action<IDrivable, IEnumerable<OwnedModel>>? Replace = null);

internal static class OwnedChildFactory {
    internal static ChildRegistration CreateFixed<T, TChild>(string key, Func<T, TChild> get)
        where T : class where TChild : OwnedModel => new(key, typeof(TChild), ChildKind.Fixed,
        (model, context) => context.WriteChild(model, get((T)model)),
        (model, context, node) => {
            var child = get((T)model);
            if (!ReferenceEquals(child.Owner, model)) throw new InvalidOperationException("Unattached fixed child.");
            context.ReadChild<TChild>(node, child);
        }, model => [get((T)model)]);

    internal static ChildRegistration CreateSlot<T, TChild>(string key, Func<T, OwnedSlot<TChild>> get)
        where T : class where TChild : OwnedModel => new(key, typeof(TChild), ChildKind.Slot,
        (model, context) => get((T)model).Value is { } child ? context.WriteChild(model, child) : null,
        (model, context, node) => get((T)model).Value = node == null ? null : context.ReadChild<TChild>(node),
        model => get((T)model).Value is { } child ? [child] : [],
        (model, children) => get((T)model).Value = (TChild?)children.SingleOrDefault());

    internal static ChildRegistration CreateList<T, TChild>(string key, Func<T, OwnedList<TChild>> get)
        where T : class where TChild : OwnedModel => new(key, typeof(TChild), ChildKind.List, (model, context) => {
            var array = new JsonArray();
            foreach (var child in get((T)model).Items) array.Add(context.WriteChild(model, child));
            return array;
        }, (model, context, node) => {
            if (node is not JsonArray array) throw new JsonException($"Expected an array for '{key}'.");
            var items = ImmutableList.CreateBuilder<TChild>();
            foreach (var item in array) items.Add(context.ReadChild<TChild>(item));
            get((T)model).Items = items.ToImmutable();
        }, model => get((T)model).Items,
        (model, children) => get((T)model).Items = children.Cast<TChild>().ToImmutableList());
}

public abstract partial class ModelBuilder<T, TBuilder> {
    /// <summary>A permanent child created and attached by the parent constructor.</summary>
    public TBuilder Owned<TChild>(string key, Func<T, TChild> get) where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        Entry.AddChild(OwnedChildFactory.CreateFixed(key, get));
        return (TBuilder)this;
    }

    /// <summary>Allow any registered subtype assignable to the declared slot.</summary>
    public TBuilder Owned<TChild>(string key, Func<T, OwnedSlot<TChild>> get) where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        Entry.AddChild(OwnedChildFactory.CreateSlot(key, get));
        return (TBuilder)this;
    }

    public TBuilder OwnedCollection<TChild>(string key, Func<T, OwnedList<TChild>> get) where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        Entry.AddChild(OwnedChildFactory.CreateList(key, get));
        return (TBuilder)this;
    }
}
