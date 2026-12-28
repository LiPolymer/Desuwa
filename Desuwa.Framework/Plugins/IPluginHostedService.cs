namespace Desuwa.Framework.Plugins;

/// <summary>
/// Application-scoped background service registered by a plugin via <see cref="PluginBuilder.HostedService{T}()"/>.
/// Started once after host initialization completes and disposed on application exit.
/// </summary>
public interface IPluginHostedService : IDisposable {
    /// <summary>
    /// Starts the background service. Avoid blocking the calling thread; use <paramref name="lifetime"/>
    /// to cancel asynchronous or periodic work when the host shuts down.
    /// </summary>
    void Start(IServiceProvider services, CancellationToken lifetime);
}
