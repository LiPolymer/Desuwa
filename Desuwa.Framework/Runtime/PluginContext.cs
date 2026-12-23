using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

public interface IPluginContext {
    IServiceProvider Services { get; }
    CancellationToken Lifetime { get; }
}

public interface IRuntimeContext : IPluginContext {
    SceneClock Clock { get; }
    ScenePurpose Purpose { get; }
    bool IsPaused { get; }
    string? DisplayName { get; }
}

public static class ServiceProviderExtensions {
    public static T? Get<T>(this IServiceProvider services) where T : class {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService(typeof(T)) as T;
    }

    public static T Require<T>(this IServiceProvider services) where T : class {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService(typeof(T)) as T
            ?? throw new InvalidOperationException($"Required service '{typeof(T).Name}' is not registered.");
    }
}
