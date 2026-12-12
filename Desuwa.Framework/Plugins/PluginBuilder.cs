using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Plugins;

public sealed class PluginBuilder {
    readonly string _pluginId;
    readonly List<PluginRegistration> _registrations = [];

    internal PluginBuilder(string pluginId) {
        ValidateId(pluginId);
        _pluginId = pluginId;
    }

    internal IReadOnlyList<PluginRegistration> Registrations => _registrations;

    public void Element<T>(string id) where T : Element, new() => Add<T>(id);
    public void Arrangement<T>(string id) where T : Arrangement, new() => Add<T>(id);
    public void Modifier<T>(string id) where T : Modifier, new() => Add<T>(id);

    void Add<T>(string id) where T : class, new() {
        ValidateId(id);
        _registrations.Add(new PluginRegistration($"{_pluginId}:{id}", typeof(T), static () => new T()));
    }

    static void ValidateId(string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Contains(':') || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("Plugin and local IDs cannot contain whitespace or ':'.", nameof(id));
    }
}
