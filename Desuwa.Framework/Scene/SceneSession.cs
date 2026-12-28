using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Scene;

public enum ScenePurpose {
    Runtime,
    Editor,
    /// <summary>Non-interactive playback. Views must avoid external actions and private live services.</summary>
    Preview
}

public sealed class SceneSession : IDisposable {
    readonly HashSet<SceneSurface> _surfaces = [];
    readonly ServiceContainer _services;
    SceneHistory? _history;
    bool _disposed;
    SceneDocument? _presentation;
    (ExposedParameter Parameter, ParameterValue Current)[] _fields = [];
    internal SceneDocument Presentation => _presentation ?? Document;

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
    internal bool IsPreview => Purpose == ScenePurpose.Preview;

    public SceneSession(SceneDocument document, PluginRegistry registry, ScenePurpose purpose = ScenePurpose.Runtime,
        IServiceProvider? sharedServices = null) {
        Purpose = purpose;
        Document = document;
        Registry = registry;
        Scheduler = new SceneScheduler(_surfaces);
        _services = new ServiceContainer(registry, ServiceScope.Scene, sharedServices);
        VariableOverrides.Changed += ApplyParameters;
    }

    // Never apply instance preferences to a document observed by history or persistence.
    // All mirrors share a single presentation copy, allocated on the first field override.
    void ApplyParameters(Guid? changed) {
        if (_disposed || Purpose == ScenePurpose.Editor || Document.Parameters.Count == 0) return;
        bool mount = _presentation == null;
        if (mount) {
            if (!Document.Parameters.Any(p => !p.Target.StartsWith("variable:", StringComparison.Ordinal) &&
                VariableOverrides.Contains(p.Id))) return;
            var serializer = new SceneSerializer(Registry);
            var copy = serializer.Deserialize(serializer.Serialize(Document));
            _fields = ParameterCatalog.Resolve(copy, Registry).Where(p => p.Source.Model is not SceneVariable)
                .Select(p => (p, p.DefaultValue)).ToArray();
            _presentation = copy;
        }
        foreach (ref var binding in _fields.AsSpan()) {
            var parameter = binding.Parameter;
            if (!mount && changed.HasValue && changed != parameter.Id) continue;
            var next = VariableOverrides.TryGet(parameter.Id, out var value) ? value : parameter.DefaultValue;
            if (next == binding.Current) continue;
            if (!parameter.Accepts(next)) next = parameter.DefaultValue;
            if (next == binding.Current) continue;
            parameter.Apply(next);
            binding.Current = next;
        }
        if (mount)
            foreach (var surface in _surfaces) surface.Remount();
    }
    public void SetEditing(bool editing) {
        if (IsPreview)
            throw new InvalidOperationException("A preview cannot be edited.");
        if (_disposed || (Purpose == ScenePurpose.Editor) == editing) return;
        Purpose = editing ? ScenePurpose.Editor : ScenePurpose.Runtime;
        _history?.SetEditing(editing);
        if (editing && _presentation != null) {
            _presentation = null;
            _fields = [];
            foreach (var surface in _surfaces) surface.Remount();
        } else if (!editing) {
            ApplyParameters(null);
        }
    }

    public SceneSurface CreateSurface(string? displayName = null) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var surface = new SceneSurface(this, displayName);
        _surfaces.Add(surface);
        return surface;
    }

    /// <summary>Mounts a private editor stack at an existing host until the returned surface is disposed.</summary>
    public SceneSurface CreateModifierPreview(ElementHost target, IReadOnlyList<Modifier> originals, Element draft) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Purpose != ScenePurpose.Editor || target.Context.Surface.Registry != Registry ||
            !ReferenceEquals(draft.Parent, Document.Root) || ReferenceEquals(draft, target.Context.Element))
            throw new InvalidOperationException("需要独立的修饰器编辑文档。");
        var surface = new SceneSurface(this, target.Context.DisplayName, target, originals, draft);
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
        VariableOverrides.Changed -= ApplyParameters;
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
