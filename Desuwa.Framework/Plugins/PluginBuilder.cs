using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Plugins;

public sealed class PluginBuilder {
    readonly string _pluginId;
    readonly List<ModelRegistration> _registrations = [];
    readonly Dictionary<Type, ServiceRegistration> _services = [];

    internal PluginBuilder(string pluginId, PluginEnvironment? environment = null) {
        ValidateId(pluginId);
        _pluginId = pluginId;
        Environment = environment ?? new PluginEnvironment(
            pluginId,
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "Desuwa", "plugin-data", pluginId),
            isBuiltIn: true);
    }

    /// <summary>Read-only environment information for this plugin (directories, manifest, host API version).</summary>
    public PluginEnvironment Environment { get; }

    internal string PluginId => _pluginId;
    internal bool Published { get; set; }

    internal IReadOnlyList<ModelRegistration> Registrations => _registrations;

    internal IReadOnlyDictionary<Type, ServiceRegistration> Services => _services;

    internal List<PrefabBuilder> Prefabs { get; } = [];

    PrefabBuilder AddPrefab(PrefabEntryInfo info, Func<PluginRegistry, PrefabDocument> create) {
        var builder = new PrefabBuilder(this, info, create);
        Prefabs.Add(builder);
        return builder;
    }

    /// <summary>Registers a linked, read-only definition. Keep the local ID and public parameter IDs stable across releases.</summary>
    public PrefabBuilder ElementPrefab(string id, string name, Func<PluginRegistry, SceneDocument> create, string? description = null) {
        var key = Qualify(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        var prefabId = PluginPrefab.IdFor(key);
        var info = new PrefabEntryInfo(prefabId, name, PrefabKind.Element, PrefabSource.Plugin, description, PluginKey: key);
        return AddPrefab(info, registry => new ElementPrefabDocument(prefabId, name, create(registry), description));
    }

    public PrefabBuilder ModifierPrefab(string id, string name, Func<PluginRegistry, ModifierPrefabContent> create, string? description = null) {
        var key = Qualify(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        var prefabId = PluginPrefab.IdFor(key);
        var info = new PrefabEntryInfo(prefabId, name, PrefabKind.Modifier, PrefabSource.Plugin, description, PluginKey: key);
        return AddPrefab(info, registry => {
            var content = create(registry);
            return new ModifierPrefabDocument(prefabId, name, content.Modifiers, content.Parameters, description) {
                Variables = content.Variables
            };
        });
    }

    internal List<FileAssetKind> FileAssets { get; } = [];
    internal List<ResourceConstraint> Constraints { get; } = [];

    public void ResourceConstraint(ResourceConstraint constraint) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(constraint);
        Constraints.Add(constraint);
    }
    internal List<FileSceneFactory> FileScenes { get; } = [];
    internal List<CollectionSceneFactory> CollectionScenes { get; } = [];

    public void CollectionScene(ResourceConstraint constraint, Func<ResourceCollection, string, SceneDocument> create) {
        EnsureMutable();
        CollectionScenes.Add(new(constraint, create));
    }
    internal List<Func<SceneSession, CancellationToken, Task>> PreviewLoaders { get; } = [];
    internal List<Func<IDiagnosticsProbe>> DiagnosticsProbes { get; } = [];
    internal List<PageRegistration> Pages { get; } = [];
    internal List<SettingsPageRegistration> SettingsPages { get; } = [];
    internal List<(string PluginId, Func<IServiceProvider, IPluginHostedService> Factory)> HostedServices { get; } = [];
    internal Func<PageContext, Control>? SettingsFactory { get; private set; }

    /// <summary>
    /// Registers a plugin-scoped settings view rendered in both the Settings sub-navigation
    /// and the Plugin Manager's Settings tab.
    /// </summary>
    public void Settings(Func<PageContext, Control> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        if (SettingsFactory != null)
            throw new InvalidOperationException($"Settings view is already registered for plugin '{_pluginId}'.");
        SettingsFactory = factory;
        var title = string.IsNullOrWhiteSpace(Environment.Manifest?.Name) ? _pluginId : Environment.Manifest!.Name;
        var entry = new SettingsPageRegistration(Qualify("settings"), _pluginId, title) {
            Placement = SettingsPagePlacement.Plugin,
            ContentFactory = factory
        };
        SettingsPages.Add(entry);
    }

    /// <summary>Registers a parameterless plugin-scoped settings control.</summary>
    public void Settings<TControl>() where TControl : Control, new() =>
        Settings(static _ => new TControl());

    /// <summary>Registers a settings sub-page inside the host's Settings navigation.</summary>
    public SettingsPageBuilder SettingsPage(string id, string title) {
        var key = Qualify(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var entry = new SettingsPageRegistration(key, _pluginId, title.Trim());
        SettingsPages.Add(entry);
        return new SettingsPageBuilder(entry);
    }

    /// <summary>Registers a settings sub-page backed by a parameterless <typeparamref name="TControl"/>.</summary>
    public SettingsPageBuilder SettingsPage<TControl>(string id, string title) where TControl : Control, new() =>
        SettingsPage(id, title).Content<TControl>();

    /// <summary>Registers an application-scoped background service started after host boot and disposed on exit.</summary>
    public void HostedService<T>(Func<IServiceProvider, T> factory) where T : class, IPluginHostedService {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        HostedServices.Add((_pluginId, services => factory(services) ?? throw new InvalidOperationException($"Hosted service factory for '{typeof(T).Name}' returned null.")));
    }

    /// <summary>Registers a parameterless application-scoped background service.</summary>
    public void HostedService<T>() where T : class, IPluginHostedService, new() =>
        HostedService(static _ => new T());

    /// <summary>Registers a main-window navigation page contributed by this plugin.</summary>
    public PageBuilder Page(string id, string title) {
        var key = Qualify(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var entry = new PageRegistration(key, _pluginId, title.Trim());
        Pages.Add(entry);
        return new PageBuilder(entry);
    }

    /// <summary>Registers a main-window navigation page backed by a parameterless <typeparamref name="TControl"/>.</summary>
    public PageBuilder Page<TControl>(string id, string title) where TControl : Control, new() =>
        Page(id, title).Content<TControl>();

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

    public void Diagnostics(Func<IDiagnosticsProbe> factory) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(factory);
        DiagnosticsProbes.Add(factory);
    }

    public OwnedBuilder<T> Model<T>(string id) where T : OwnedModel, new() =>
        new(Add(new OwnedRegistration(Qualify(id), typeof(T), static () => new T())));

    /// <summary>Registers an <see cref="OwnedModel"/> using its <see cref="ModelAttribute"/> metadata.</summary>
    public OwnedBuilder<T> Model<T>() where T : OwnedModel, new() {
        var attr = typeof(T).GetCustomAttribute<ModelAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Type '{typeof(T).Name}' must be decorated with [Model(\"id\")] to use Model<T>().");
        return Model<T>(attr.Id);
    }

    public ElementBuilder<T> Element<T>(string id) where T : Element, new() =>
        new(Add(new ElementRegistration(Qualify(id), typeof(T), static () => new T())));

    /// <summary>Registers an <see cref="Element"/> using its <see cref="ElementAttribute"/> metadata.</summary>
    public ElementBuilder<T> Element<T>() where T : Element, new() {
        var attr = typeof(T).GetCustomAttribute<ElementAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Type '{typeof(T).Name}' must be decorated with [Element(\"id\")] to use Element<T>().");
        var builder = Element<T>(attr.Id);
        if (!string.IsNullOrWhiteSpace(attr.Name) && !string.IsNullOrWhiteSpace(attr.Category))
            builder.Catalog(attr.Name, attr.Category);
        return builder;
    }

    /// <summary>Registers an <see cref="Element"/> and its <typeparamref name="TView"/> using <see cref="ElementAttribute"/> metadata.</summary>
    public ElementBuilder<TElement> Element<TElement, TView>()
        where TElement : Element, new()
        where TView : Control, new() =>
        Element<TElement>().View<TView>();

    public ArrangementBuilder<T> Arrangement<T>(string id) where T : Arrangement, new() =>
        new(Add(new ArrangementRegistration(Qualify(id), typeof(T), static () => new T())));

    /// <summary>Registers an <see cref="Arrangement"/> using its <see cref="ArrangementAttribute"/> metadata.</summary>
    public ArrangementBuilder<T> Arrangement<T>() where T : Arrangement, new() {
        var attr = typeof(T).GetCustomAttribute<ArrangementAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Type '{typeof(T).Name}' must be decorated with [Arrangement(\"id\")] to use Arrangement<T>().");
        var builder = Arrangement<T>(attr.Id);
        if (!string.IsNullOrWhiteSpace(attr.Name))
            builder.Catalog(attr.Name);
        return builder;
    }

    public ModifierBuilder<T> Modifier<T>(string id) where T : Modifier, new() =>
        new(Add(new ModifierRegistration(Qualify(id), typeof(T), static () => new T())));

    /// <summary>Registers a <see cref="Modifier"/> using its <see cref="ModifierAttribute"/> metadata.</summary>
    public ModifierBuilder<T> Modifier<T>() where T : Modifier, new() {
        var attr = typeof(T).GetCustomAttribute<ModifierAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Type '{typeof(T).Name}' must be decorated with [Modifier(\"id\")] to use Modifier<T>().");
        var builder = Modifier<T>(attr.Id);
        if (!string.IsNullOrWhiteSpace(attr.Name) && !string.IsNullOrWhiteSpace(attr.Category))
            builder.Catalog(attr.Name, attr.Category);
        return builder;
    }

    /// <summary>Registers a <see cref="Modifier"/> and its <typeparamref name="TRuntime"/> using <see cref="ModifierAttribute"/> metadata.</summary>
    public ModifierBuilder<TModifier> Modifier<TModifier, TRuntime>()
        where TModifier : Modifier, new()
        where TRuntime : class, IModifierRuntime<TModifier>, new() =>
        Modifier<TModifier>().Runtime<TRuntime>();

    public void Service<T>(Func<T> factory) where T : class =>
        Service(ServiceScope.Scene, factory);

    public void Service<T>(ServiceScope scope, Func<T> factory) where T : class {
        ArgumentNullException.ThrowIfNull(factory);
        Service(scope, _ => factory());
    }

    public void Service<T>(Func<IServiceProvider, T> factory) where T : class =>
        Service(ServiceScope.Scene, factory);

    public void Service<T>(ServiceScope scope, Func<IServiceProvider, T> factory) where T : class =>
        AddService(scope, factory, owned: true);

    /// <summary>Shares an existing application service. Its owner, not the service container, disposes it.</summary>
    public void ServiceInstance<T>(T instance) where T : class {
        ArgumentNullException.ThrowIfNull(instance);
        AddService<T>(ServiceScope.Application, _ => instance, owned: false);
    }

    void AddService<T>(ServiceScope scope, Func<IServiceProvider, T> factory, bool owned) where T : class {
        EnsureMutable();
        if (!Enum.IsDefined(scope))
            throw new ArgumentOutOfRangeException(nameof(scope));
        ArgumentNullException.ThrowIfNull(factory);
        if (!_services.TryAdd(typeof(T), new ServiceRegistration(PluginId, scope, factory, owned)))
            throw new InvalidOperationException($"Service '{typeof(T)}' is already registered.");
    }

    public DriverBuilder<T> Driver<T>(string id) where T : Driver, new() =>
        new(Add(new DriverRegistration(Qualify(id), typeof(T), static () => new T())));

    /// <summary>Registers a <see cref="Driver"/> using its <see cref="DriverAttribute"/> metadata.</summary>
    public DriverBuilder<T> Driver<T>() where T : Driver, new() {
        var attr = typeof(T).GetCustomAttribute<DriverAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Type '{typeof(T).Name}' must be decorated with [Driver(\"id\")] to use Driver<T>().");
        var builder = Driver<T>(attr.Id);
        if (!string.IsNullOrWhiteSpace(attr.Label) && !string.IsNullOrWhiteSpace(attr.Category))
            builder.Catalog(attr.Label, attr.Category);
        return builder;
    }

    string Qualify(string id) {
        EnsureMutable();
        ValidateId(id);
        return $"{_pluginId}:{id}";
    }

    T Add<T>(T entry) where T : ModelRegistration {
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
