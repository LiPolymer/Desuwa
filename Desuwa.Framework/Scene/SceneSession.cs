using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

public sealed class SceneSession : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly SessionServices _services;
    bool _disposed;

    public SceneDocument Document { get; }
    public PluginRegistry Registry { get; }
    public IServiceProvider Services => _services;

    public SceneSession(SceneDocument document, PluginRegistry registry) {
        Document = document;
        Registry = registry;
        _services = new SessionServices(registry);
    }

    public SceneSurface CreateSurface(string? displayName = null) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var surface = new SceneSurface(this, displayName);
        _surfaces.Add(surface);
        return surface;
    }

    internal void Release(SceneSurface surface) => _surfaces.Remove(surface);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var surface in _surfaces)
            surface.Dispose();
        _services.Dispose();
    }

    sealed class SessionServices(PluginRegistry registry) : IServiceProvider, IDisposable {
        readonly Dictionary<Type, object> _instances = [];
        bool _disposed;

        public object? GetService(Type serviceType) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_instances.TryGetValue(serviceType, out var instance))
                return instance;
            instance = registry.CreateService(serviceType);
            if (instance is not null)
                _instances.Add(serviceType, instance);
            return instance;
        }

        public void Dispose() {
            _disposed = true;
            foreach (var service in _instances.Values) {
                if (service is IDisposable disposable)
                    disposable.Dispose();
            }
            _instances.Clear();
        }
    }
}
