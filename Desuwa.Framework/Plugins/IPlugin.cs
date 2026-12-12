namespace Desuwa.Framework.Plugins;

public interface IPlugin {
    string Id { get; }
    void Register(PluginBuilder builder);
}
