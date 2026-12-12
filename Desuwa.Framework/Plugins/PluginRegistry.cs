namespace Desuwa.Framework.Plugins;

public sealed class PluginRegistration {
    readonly Func<object> _factory;

    internal PluginRegistration(string id, Type modelType, Func<object> factory) {
        Id = id;
        ModelType = modelType;
        _factory = factory;
    }

    public string Id { get; }
    public Type ModelType { get; }

    public T Create<T>() where T : class {
        if (!typeof(T).IsAssignableFrom(ModelType))
            throw new InvalidOperationException($"'{Id}' is not a {typeof(T).Name}.");
        return (T)_factory();
    }
}

public sealed class PluginRegistry {
    readonly Dictionary<string, PluginRegistration> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<Type, PluginRegistration> _byType = [];

    internal PluginRegistry() { }

    public IReadOnlyCollection<PluginRegistration> Registrations => _byId.Values;
    public PluginRegistration this[string id] => _byId[id];
    public PluginRegistration this[Type modelType] => _byType[modelType];

    internal void Register(IReadOnlyList<PluginRegistration> entries) {
        // Validate the entire plugin before publishing either lookup direction.
        HashSet<string> ids = new(StringComparer.Ordinal);
        HashSet<Type> types = [];
        foreach (var entry in entries) {
            if (_byId.ContainsKey(entry.Id) || !ids.Add(entry.Id))
                throw new InvalidOperationException($"Duplicate registration ID '{entry.Id}'.");
            if (_byType.ContainsKey(entry.ModelType) || !types.Add(entry.ModelType))
                throw new InvalidOperationException($"Model type '{entry.ModelType}' is already registered.");
        }

        foreach (var entry in entries) {
            _byId.Add(entry.Id, entry);
            _byType.Add(entry.ModelType, entry);
        }
    }
}
