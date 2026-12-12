namespace Desuwa.Framework.Plugins;

public sealed class PluginLoader {
    readonly HashSet<string> _loaded = new(StringComparer.Ordinal);

    public PluginRegistry Registry { get; } = new();

    public void Load(IPlugin plugin) {
        ArgumentNullException.ThrowIfNull(plugin);
        string id = plugin.Id;
        if (_loaded.Contains(id))
            throw new InvalidOperationException($"Plugin '{id}' is already loaded.");

        var builder = new PluginBuilder(id);
        plugin.Register(builder);
        Registry.Register(builder.Registrations);
        _loaded.Add(id);
    }
}
