using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class PluginBuilder {
    readonly string _pluginId;
    readonly List<PluginRegistration> _registrations = [];
    readonly Dictionary<Type, Func<object>> _services = [];

    internal PluginBuilder(string pluginId) {
        ValidateId(pluginId);
        _pluginId = pluginId;
    }

    internal bool Published { get; set; }

    internal IReadOnlyList<PluginRegistration> Registrations => _registrations;

    internal IReadOnlyDictionary<Type, Func<object>> Services => _services;

    internal Action<int, JsonObject>? SceneMigration { get; private set; }
    internal List<FileAssetKind> FileAssets { get; } = [];
    internal List<FileSceneFactory> FileScenes { get; } = [];
    internal List<Func<SceneSession, CancellationToken, Task>> PreviewLoaders { get; } = [];
    internal List<IDriverSourceFactory> DriverSources { get; } = [];

    public void FileAsset(string id, FileSlotType type, Func<string, CancellationToken, Task<Bitmap>> thumbnailAsync,
        Func<FileReference, Element>? createElement = null, bool isPlayable = false,
        Func<string, IAssetPreview>? createPreview = null) {
        EnsureMutable();
        ValidateId(id);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(thumbnailAsync);
        FileAssets.Add(new FileAssetKind($"{_pluginId}:{id}", type, thumbnailAsync, createElement, isPlayable, createPreview));
    }

    public void FileScene(FileSlotType type, Func<FileReference, string, SceneDocument> create) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(create);
        FileScenes.Add(new FileSceneFactory(type, create));
    }

    public void PreparePreview(Func<SceneSession, CancellationToken, Task> load) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(load);
        PreviewLoaders.Add(load);
    }

    /// <summary>Upgrade this plugin's records in a legacy scene root before model construction.
    /// Receives the original schema version. Leave unrelated records and extension fields intact.</summary>
    public void MigrateScene(Action<int, JsonObject> upgrade) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(upgrade);
        if (SceneMigration != null)
            throw new InvalidOperationException($"Plugin '{_pluginId}' already registered a scene migration.");
        SceneMigration = upgrade;
    }

    public ElementBuilder<T> Element<T>(string id) where T : Element, new() => new(Add<T>(id));
    public ArrangementBuilder<T> Arrangement<T>(string id) where T : Arrangement, new() => new(Add<T>(id));
    public ModifierBuilder<T> Modifier<T>(string id) where T : Modifier, new() => new(Add<T>(id));

    public void Service<T>(Func<T> factory) where T : class {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (!_services.TryAdd(typeof(T), factory))
            throw new InvalidOperationException($"Service '{typeof(T)}' is already registered.");
    }

    public void DriverSource(DriverSourceDescriptor descriptor, Func<SceneSurface, IDriverRuntime> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.Id);
        if (descriptor.Id.StartsWith("core:", StringComparison.Ordinal))
            throw new ArgumentException("Plugin driver source IDs cannot use the reserved 'core:' prefix.", nameof(descriptor));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in descriptor.Parameters) {
            if (string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id) || !p.Accepts(p.Default) ||
                !double.IsFinite(p.Min) || !double.IsFinite(p.Max) || !double.IsFinite(p.Step) || p.Step <= 0 ||
                !double.IsFinite(p.DisplayScale) || p.DisplayScale <= 0 ||
                p.Choices.Any(c => string.IsNullOrWhiteSpace(c.Id)) || p.Choices.DistinctBy(c => c.Id).Count() != p.Choices.Length)
                throw new ArgumentException($"Invalid driver parameter '{p.Id}'.", nameof(descriptor));
        }
        ids.Clear();
        foreach (var stack in descriptor.Stacks)
            if (string.IsNullOrWhiteSpace(stack.Id) || stack.Id.StartsWith('$') || !ids.Add(stack.Id) || stack.MaxCount is <= 0)
                throw new ArgumentException($"Invalid driver stack '{stack.Id}'.", nameof(descriptor));
        if (descriptor.TransparentStack is { } transparent && !ids.Contains(transparent))
            throw new ArgumentException($"Missing transparent stack '{transparent}'.", nameof(descriptor));
        DriverSources.Add(new DelegateDriverSourceFactory(descriptor, factory));
    }

    PluginRegistration Add<T>(string id) where T : class, new() {
        EnsureMutable();
        ValidateId(id);
        var entry = new PluginRegistration($"{_pluginId}:{id}", typeof(T), static () => new T());
        _registrations.Add(entry);
        return entry;
    }

    void EnsureMutable() {
        if (Published)
            throw new InvalidOperationException($"Plugin '{_pluginId}' is already registered.");
    }

    static void ValidateId(string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Contains(':') || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("Plugin and local IDs cannot contain whitespace or ':'.", nameof(id));
    }
}
