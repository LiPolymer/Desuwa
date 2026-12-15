using Desuwa.Framework.Expressions;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

public enum ScenePurpose { Runtime, Editor, Preview, Thumbnail }

public sealed class SceneSession : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly SessionServices _services;
    bool _disposed;

    public SceneDocument Document { get; }
    public PluginRegistry Registry { get; }
    public IServiceProvider Services => _services;
    internal SceneScheduler Scheduler { get; }
    public SceneClock Clock => Scheduler.Clock;
    public DayProgress Day { get; }
    public SceneExpressions Expressions { get; }
    public int SurfaceCount => _surfaces.Count;

    public ScenePurpose Purpose { get; private set; }
    internal bool IsPreview => Purpose is ScenePurpose.Preview or ScenePurpose.Thumbnail;

    public SceneSession(SceneDocument document, PluginRegistry registry, ScenePurpose purpose = ScenePurpose.Runtime,
        TimeProvider? timeProvider = null) {
        Purpose = purpose;
        Document = document;
        Registry = registry;
        Scheduler = new SceneScheduler(_surfaces);
        var time = timeProvider ?? TimeProvider.System;
        Day = new DayProgress(Clock, time);
        Expressions = new SceneExpressions(document, registry, Day, time);
        _services = new SessionServices(registry);
    }

    // The editor operates on the mounted desktop, not a second copy of the document.
    public void SetEditing(bool editing) {
        if (IsPreview)
            throw new InvalidOperationException("A preview cannot be edited.");
        Purpose = editing ? ScenePurpose.Editor : ScenePurpose.Runtime;
        if (!editing)
            Day.Preview = null;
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
        // Disposing one mirror may briefly change the demand of a surviving player.
        // Keep its clock usable until all view and service owners have detached.
        foreach (var surface in _surfaces)
            surface.Dispose();
        _surfaces.Clear();
        Expressions.Dispose();
        _services.Dispose();
        Scheduler.Close();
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
