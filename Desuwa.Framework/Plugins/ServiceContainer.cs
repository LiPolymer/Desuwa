using System.Runtime.ExceptionServices;

namespace Desuwa.Framework.Plugins;

public enum ServiceScope {
    Scene,
    Workspace,
    Application,
}

internal readonly record struct ServiceRegistration(string PluginId, ServiceScope Scope, Func<IServiceProvider, object> Factory, bool Owned);

internal sealed class ServiceContainer : IServiceProvider, IDisposable {
    readonly PluginRegistry _registry;
    readonly ServiceScope _scope;
    readonly IServiceProvider? _parent;
    readonly Dictionary<Type, object> _instances = [];
    readonly List<IDisposable> _disposables = [];
    HashSet<Type>? _creating;
    bool _disposed;

    public ServiceContainer(PluginRegistry registry, ServiceScope scope, IServiceProvider? parent = null) {
        ArgumentNullException.ThrowIfNull(registry);
        if (!Enum.IsDefined(scope))
            throw new ArgumentOutOfRangeException(nameof(scope));
        _registry = registry;
        _scope = scope;
        _parent = parent;
    }

    public object? GetService(Type serviceType) {
        ArgumentNullException.ThrowIfNull(serviceType);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_instances.TryGetValue(serviceType, out var existing))
            return existing;

        if (!_registry.TryGetService(serviceType, out var registration))
            return _parent?.GetService(serviceType);

        // Prevent broader containers from capturing narrower-scoped services.
        if (registration.Scope < _scope)
            return null;

        // Delegate broader services upstream; fall back to local instance when no
        // matching parent container exists (e.g., isolated preview or test sessions).
        if (registration.Scope > _scope && _parent?.GetService(serviceType) is { } upstream)
            return upstream;

        if (!(_creating ??= []).Add(serviceType))
            throw new InvalidOperationException($"Circular service dependency involving '{serviceType.Name}'.");

        try {
            var instance = registration.Factory(this)
                ?? throw new InvalidOperationException($"Service factory for '{serviceType.Name}' returned null.");
            _instances.Add(serviceType, instance);
            if (registration.Owned && instance is IDisposable disposable)
                _disposables.Add(disposable);
            return instance;
        } finally {
            _creating.Remove(serviceType);
        }
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;

        List<Exception>? errors = null;
        try {
            for (int i = _disposables.Count - 1; i >= 0; i--) {
                try {
                    _disposables[i].Dispose();
                } catch (Exception ex) {
                    (errors ??= []).Add(ex);
                }
            }
        } finally {
            _disposables.Clear();
            _instances.Clear();
        }

        if (errors is { Count: 1 })
            ExceptionDispatchInfo.Throw(errors[0]);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }
}
