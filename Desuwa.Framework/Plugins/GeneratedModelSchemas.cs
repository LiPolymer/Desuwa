using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Registry for compile-time <c>[ModelProperty]</c> field schemas.
/// Pure content model (no UI dependencies).
/// </summary>
public static class GeneratedModelSchemas {
    static readonly ConcurrentDictionary<Type, ModelField[]> Schemas = new();

    /// <summary>Called by generated static sentinel fields to attach pre-bound descriptors to <typeparamref name="TModel"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool Register<TModel>(params ModelField[] fields) where TModel : class, IDrivable {
        ArgumentNullException.ThrowIfNull(fields);
        Schemas[typeof(TModel)] = fields;
        return true;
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
            if (!Schemas.TryGetValue(type, out var fields))
                continue;
            for (int i = 0; i < fields.Length; i++)
                ModelBuilder.RegisterBoundField(entry, fields[i]);
        }
    }
}
