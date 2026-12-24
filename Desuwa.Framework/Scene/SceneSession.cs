using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

public enum ScenePurpose { Runtime, Editor, Preview, Thumbnail }

public sealed class SceneSession : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly ServiceContainer _services;
    SceneHistory? _history;
    bool _disposed;

    public SceneDocument Document { get; }
    public VariableOverrides VariableOverrides { get; } = new();
    public PluginRegistry Registry { get; }
    public IServiceProvider Services => _services;
    internal SceneScheduler Scheduler { get; }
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
        _services = new ServiceContainer(registry, ServiceScope.Scene, sharedServices);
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
}
