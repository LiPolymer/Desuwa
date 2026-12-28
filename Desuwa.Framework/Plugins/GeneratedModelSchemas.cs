using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Registry for compile-time <c>[ModelProperty]</c>, <c>[Owned]</c>, and <c>[OwnedCollection]</c> schemas.
/// Pure content model (no UI dependencies).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedModelSchemas {
    static readonly ConcurrentDictionary<Type, ModelField[]> FieldSchemas = new();
    static readonly ConcurrentDictionary<Type, Action<ModelRegistration>[]> ChildSchemas = new();

    /// <summary>Called by generated static sentinel fields to attach pre-bound field descriptors to <typeparamref name="TModel"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool Register<TModel>(params ModelField[] fields) where TModel : class, IDrivable {
        ArgumentNullException.ThrowIfNull(fields);
        FieldSchemas[typeof(TModel)] = fields;
        return true;
    }

    /// <summary>Called by generated static sentinel fields to attach owned child registrations to <typeparamref name="TModel"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool RegisterChildren<TModel>(params Action<ModelRegistration>[] children) where TModel : class, IDrivable {
        ArgumentNullException.ThrowIfNull(children);
        ChildSchemas[typeof(TModel)] = children;
        return true;
    }

    /// <summary>Creates a deferred fixed-child registration action for generated <c>[Owned]</c> properties.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<ModelRegistration> Owned<TModel, TChild>(string key, Func<TModel, TChild> get)
        where TModel : class where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        return entry => entry.AddChild(OwnedChildFactory.CreateFixed(key, get));
    }

    /// <summary>Creates a deferred replaceable-slot registration action for generated <c>[Owned]</c> <see cref="OwnedSlot{T}"/> properties.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<ModelRegistration> OwnedSlot<TModel, TChild>(string key, Func<TModel, OwnedSlot<TChild>> get)
        where TModel : class where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        return entry => entry.AddChild(OwnedChildFactory.CreateSlot(key, get));
    }

    /// <summary>Creates a deferred owned-list registration action for generated <c>[OwnedCollection]</c> properties.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Action<ModelRegistration> OwnedCollection<TModel, TChild>(string key, Func<TModel, OwnedList<TChild>> get)
        where TModel : class where TChild : OwnedModel {
        ArgumentNullException.ThrowIfNull(get);
        return entry => entry.AddChild(OwnedChildFactory.CreateList(key, get));
    }

    internal static void Apply(Type modelType, ModelRegistration entry) {
        var chain = new Stack<Type>();
        for (Type? current = modelType; current != null && current != typeof(ModelNode) && current != typeof(object); current = current.BaseType) {
            if (!typeof(ModelNode).IsAssignableFrom(current))
                break;
            chain.Push(current);
        }

        while (chain.Count > 0) {
            var type = chain.Pop();
            RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            if (FieldSchemas.TryGetValue(type, out var fields)) {
                for (int i = 0; i < fields.Length; i++)
                    ModelBuilder.RegisterBoundField(entry, fields[i]);
            }
            if (ChildSchemas.TryGetValue(type, out var children)) {
                for (int i = 0; i < children.Length; i++)
                    children[i](entry);
            }
        }
    }
}
