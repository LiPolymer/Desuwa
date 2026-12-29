using System.Runtime.ExceptionServices;

namespace Desuwa.Framework.Plugins;

/// <summary>Factories run in their declared scope and may depend only on that scope or a broader one.</summary>
public enum ServiceScope {
    /// <summary>One instance per scene session, shared by its display surfaces.</summary>
    Scene,
    /// <summary>Shared by sessions in one workspace. Independent editors have their own workspace.</summary>
    Workspace,
    /// <summary>Shared across workspaces under the same application root.</summary>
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

    // For a private chain only. Shared parents must outlive their children and are never adopted.
    internal ServiceContainer CreateOwningChild(ServiceScope scope) {
        var child = new ServiceContainer(_registry, scope, this);
        child._disposables.Add(this);
        return child;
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

        // Missing ancestors must not turn a shared service into a local singleton.
        if (registration.Scope > _scope)
            return _parent?.GetService(serviceType);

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
