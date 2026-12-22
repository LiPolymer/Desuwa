using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

public enum ScenePurpose { Runtime, Editor, Preview, Thumbnail }

public sealed class SceneSession : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly SessionServices _services;
    SceneHistory? _history;
    bool _disposed;

    public SceneDocument Document { get; }
    public PluginRegistry Registry { get; }
    public IServiceProvider Services => _services;
    internal SceneScheduler Scheduler { get; }
    internal DriverPhaseStore DriverPhases { get; }
    public SceneClock Clock => Scheduler.Clock;
    public int SurfaceCount => _surfaces.Count;

    // Lazy: passive wallpapers and gallery previews never pay for editor history.
    public SceneHistory History {
        get {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsPreview)
                throw new InvalidOperationException("A preview cannot be edited.");
            return _history ??= new SceneHistory(Document, Purpose == ScenePurpose.Editor);
        }
    }

    public ScenePurpose Purpose { get; private set; }
    internal bool IsPreview => Purpose is ScenePurpose.Preview or ScenePurpose.Thumbnail;

    public SceneSession(SceneDocument document, PluginRegistry registry, ScenePurpose purpose = ScenePurpose.Runtime,
        IServiceProvider? sharedServices = null) {
        Purpose = purpose;
        Document = document;
        Registry = registry;
        Scheduler = new SceneScheduler(_surfaces);
        DriverPhases = new DriverPhaseStore(Scheduler.Clock);
        _services = new SessionServices(registry, sharedServices);
    }

    // The editor operates on the mounted desktop, not a second copy of the document.
    public void SetEditing(bool editing) {
        if (IsPreview)
            throw new InvalidOperationException("A preview cannot be edited.");
        Purpose = editing ? ScenePurpose.Editor : ScenePurpose.Runtime;
        _history?.SetEditing(editing);
    }

    public SceneSurface CreateSurface(string? displayName = null) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var surface = new SceneSurface(this, displayName);
        _surfaces.Add(surface);
        return surface;
    }

    internal void Release(SceneSurface surface) {
        if (!_disposed)
            _surfaces.Remove(surface);
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _history?.Dispose();
        // Disposing one mirror may briefly change the demand of a surviving player.
        // Keep its clock usable until all view and service owners have detached.
        foreach (var surface in _surfaces)
            surface.Dispose();
        _surfaces.Clear();
        _services.Dispose();
        Scheduler.Close();
    }

    sealed class SessionServices(PluginRegistry registry, IServiceProvider? sharedServices) : IServiceProvider, IDisposable {
        readonly Dictionary<Type, object> _instances = [];
        bool _disposed;

        public object? GetService(Type serviceType) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // The host owns shared services; a scene does not dispose them.
            if (sharedServices?.GetService(serviceType) is { } shared)
                return shared;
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
