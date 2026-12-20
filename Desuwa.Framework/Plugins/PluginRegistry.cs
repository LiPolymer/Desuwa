using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class PluginRegistration {
    delegate void StateCodec(object model, JsonObject data, bool writing);

    readonly Func<object> _factory;
    StateCodec? _state;
    StateCodec? _placementState;
    List<GizmoRegistration>? _gizmos;
    List<ReferenceBinding>? _references;
    List<ReferenceBinding>? _placementReferences;
    List<DriverSlot>? _driverSlots;
    List<DriverSlot>? _placementDriverSlots;
    Dictionary<string, DriverSlot>? _driverSlotMap;
    Dictionary<string, DriverSlot>? _placementDriverSlotMap;
    Dictionary<(bool Placement, bool Multi), InspectorRegistration>? _inspectors;

    internal PluginRegistration(string id, Type modelType, Func<object> factory) {
        Id = id;
        ModelType = modelType;
        _factory = factory;
    }

    public string Id { get; }
    public Type ModelType { get; }
    public ElementCatalogEntry? Catalog { get; internal set; }
    public ModifierCatalogEntry? ModifierCatalog { get; internal set; }
    public string? ArrangementName { get; internal set; }
    public IReadOnlyList<GizmoRegistration> Gizmos { get; private set; } = [];

    internal bool Published { get; set; }
    internal Action<ElementHost>? ViewFactory { get; set; }
    internal Action<ElementHost>? PreviewFactory { get; set; }
    internal Func<Arrangement, ElementContext, IArrangementPresenter>? PresenterFactory { get; set; }
    internal Func<Arrangement, Element, Placement>? PlacementResolver { get; set; }
    internal Action<Arrangement, Element, Point>? ChildPositioner { get; set; }
    internal Func<Modifier, ModifierContext, ModifierMount>? MountModifier { get; set; }
    internal List<Func<Element, string?>>? ModifierRequirements { get; set; }
    internal bool SingleModifier { get; set; }

    internal void AddReference(ReferenceBinding slot, bool placement) {
        if (Published)
            throw new InvalidOperationException($"Cannot add a reference to published registration '{Id}'.");
        ref var slots = ref (placement ? ref _placementReferences : ref _references);
        (slots ??= []).Add(slot);
    }

    internal List<ReferenceBinding>? References(bool placement) => placement ? _placementReferences : _references;

    internal void AddDriverSlot(DriverSlot slot, bool placement) {
        if (Published)
            throw new InvalidOperationException($"Cannot add a driver slot to published registration '{Id}'.");
        ref var slots = ref (placement ? ref _placementDriverSlots : ref _driverSlots);
        ref var map = ref (placement ? ref _placementDriverSlotMap : ref _driverSlotMap);
        slots ??= [];
        map ??= new Dictionary<string, DriverSlot>(StringComparer.Ordinal);
        if (!map.TryAdd(slot.Id, slot))
            throw new InvalidOperationException($"Duplicate driver slot '{slot.Id}' on '{Id}'.");
        slots.Add(slot);
    }

    public IReadOnlyList<DriverSlot> GetDriverSlots(bool placement = false) =>
        (placement ? _placementDriverSlots : _driverSlots) is { } list ? list : [];

    internal IReadOnlyDictionary<string, DriverSlot>? GetDriverSlotMap(bool placement = false) =>
        placement ? _placementDriverSlotMap : _driverSlotMap;

    internal void AddState<T>(Action<T, JsonObject> write, Action<T, JsonObject> read, bool placement) where T : class {
        ref var codec = ref (placement ? ref _placementState : ref _state);
        if (Published || codec is not null)
            throw new InvalidOperationException($"Cannot redefine state for '{Id}'.");
        codec = (model, data, writing) => {
            try {
                (writing ? write : read)((T)model, data);
            } catch (Exception e) when (e is InvalidOperationException or FormatException or OverflowException
                                         or ArgumentException or KeyNotFoundException) {
                throw new JsonException($"Invalid state for '{Id}'.", e);
            }
        };
    }

    internal void WriteState(object model, JsonObject data, bool placement = false) =>
        (placement ? _placementState : _state)?.Invoke(model, data, writing: true);

    internal void ReadState(object model, JsonObject data, bool placement = false) =>
        (placement ? _placementState : _state)?.Invoke(model, data, writing: false);

    internal void AddInspector(InspectorRegistration inspector, bool placement, bool multi) {
        if (Published || !(_inspectors ??= []).TryAdd((placement, multi), inspector))
            throw new InvalidOperationException($"Cannot redefine the inspector for '{Id}'.");
    }

    public InspectorRegistration? GetInspector(bool multi, bool placement = false) =>
        _inspectors?.GetValueOrDefault((placement, multi));

    public void PositionChild(Arrangement layout, Element child, Point position) =>
        ChildPositioner?.Invoke(layout, child, position);

    public Placement ResolvePlacement(Arrangement arrangement, Element child) =>
        PlacementResolver?.Invoke(arrangement, child)
        ?? throw new InvalidOperationException($"No placement resolver registered for '{Id}'.");

    internal void AddGizmo<T, TGizmo>(GizmoActivation activation, bool isPlacement = false)
        where T : class where TGizmo : IGizmo<T>, new() {
        if (Published)
            throw new InvalidOperationException($"Cannot add a gizmo to published registration '{Id}'.");
        if (_gizmos is null) {
            _gizmos = [];
            Gizmos = _gizmos.AsReadOnly();
        }
        _gizmos.Add(new GizmoRegistration<T, TGizmo>(activation, isPlacement));
    }

    internal IArrangementPresenter CreatePresenter(Arrangement arrangement, ElementContext context) =>
        PresenterFactory?.Invoke(arrangement, context)
        ?? throw new InvalidOperationException($"No arrangement presenter registered for '{Id}'.");

    public T Create<T>() where T : class {
        if (!typeof(T).IsAssignableFrom(ModelType))
            throw new InvalidOperationException($"'{Id}' cannot be created as {typeof(T).Name}.");
        return (T)_factory();
    }
}

public sealed class PluginRegistry {
    readonly Dictionary<string, PluginRegistration> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<Type, PluginRegistration> _byType = [];
    readonly Dictionary<Type, Func<object>> _services = [];
    Action<int, JsonObject>? _sceneMigrations;
    readonly List<FileAssetKind> _fileAssets = [];
    readonly List<FileSceneFactory> _fileScenes = [];
    readonly List<Func<SceneSession, CancellationToken, Task>> _previewLoaders = [];
    readonly Dictionary<string, IDriverSourceFactory> _driverSources = new(StringComparer.Ordinal);

    public IReadOnlyList<FileAssetKind> FileAssets => _fileAssets;
    public IReadOnlyList<FileSceneFactory> FileScenes => _fileScenes;
    public IReadOnlyDictionary<string, IDriverSourceFactory> DriverSources => _driverSources;

    public DriverSourceDescriptor? FindDriverSource(string id) =>
        _driverSources.TryGetValue(id, out var factory) ? factory.Descriptor : null;

    public async Task PreparePreviewAsync(SceneSession session, CancellationToken token) {
        foreach (var load in _previewLoaders)
            await load(session, token);
    }

    internal PluginRegistry() {
        foreach (var source in BuiltInDriverSources.All)
            _driverSources.Add(source.Descriptor.Id, source);
    }

    public IReadOnlyCollection<PluginRegistration> Registrations => _byId.Values;
    public PluginRegistration this[string id] => _byId[id];
    public PluginRegistration this[Type modelType] => _byType[modelType];

    public void SelectArrangement(IContainer container, PluginRegistration entry) {
        if (entry.ArrangementName == null || this[entry.ModelType] != entry)
            throw new ArgumentException("Unknown arrangement.", nameof(entry));
        var previous = container.Arrangement;
        if (previous.GetType() == entry.ModelType)
            return;
        var children = container.Children;
        children.PrepareChange();
        children.Remember(previous);
        var next = children.Placements.Keys.FirstOrDefault(layout => layout.GetType() == entry.ModelType)
            ?? entry.Create<Arrangement>();
        children.Remember(next);
        container.Arrangement = next;
    }

    public string ModifierName(Modifier model) {
        if (model is MissingModifier missing)
            return missing.OriginalType;
        var entry = this[model.GetType()];
        return entry.ModifierCatalog?.Name ?? entry.GetInspector(false)?.Title ?? entry.Id;
    }

    // Add/duplicate must respect the instance limit even when the first copy is off.
    // For an already attached stack, only the first enabled instance can run.
    public string? ModifierIssue(Element element, PluginRegistration entry, Modifier? existing = null) {
        if (entry.ModelType == typeof(MissingModifier))
            return "缺少提供此修饰器的插件。";
        if (entry.ModifierRequirements != null) {
            foreach (var requirement in entry.ModifierRequirements) {
                if (requirement(element) is { } issue)
                    return issue;
            }
        }
        if (entry.SingleModifier) {
            foreach (var other in element.Modifiers) {
                if (other == existing && existing.IsEnabled)
                    break;
                if (other != existing && other.GetType() == entry.ModelType && (existing == null || other.IsEnabled))
                    return "此修饰器仅允许一个实例。";
            }
        }
        return null;
    }

    public Modifier Duplicate(Modifier source) {
        if (source is MissingModifier)
            throw new InvalidOperationException("Cannot duplicate an unavailable modifier.");
        var entry = this[source.GetType()];
        var copy = entry.Create<Modifier>();
        var data = new JsonObject();
        entry.WriteState(source, data);
        entry.ReadState(copy, data);
        copy.IsEnabled = source.IsEnabled;
        copy.Drivers = source.Drivers;
        return copy;
    }

    public PluginRegistration? Find(string id) => _byId.GetValueOrDefault(id);

    internal object? CreateService(Type type) => _services.GetValueOrDefault(type)?.Invoke();

    internal void MigrateScene(int version, JsonObject root) =>
        _sceneMigrations?.Invoke(version, root);

    internal void Register(PluginBuilder builder) {
        // Validate the entire plugin before publishing any factories.
        foreach (var type in builder.Services.Keys) {
            if (_services.ContainsKey(type))
                throw new InvalidOperationException($"Service '{type}' is already registered.");
        }
        var entries = builder.Registrations;
        HashSet<string> ids = new(StringComparer.Ordinal);
        HashSet<Type> types = [];
        foreach (var entry in entries) {
            if (entry.ArrangementName != null && entry.PresenterFactory == null)
                throw new InvalidOperationException($"Layout '{entry.Id}' needs a presenter.");
            if (entry.Catalog != null && entry.ViewFactory == null)
                throw new InvalidOperationException($"Catalog element '{entry.Id}' needs a view.");
            if (_byId.ContainsKey(entry.Id) || !ids.Add(entry.Id))
                throw new InvalidOperationException($"Duplicate registration ID '{entry.Id}'.");
            if (_byType.ContainsKey(entry.ModelType) || !types.Add(entry.ModelType))
                throw new InvalidOperationException($"Model type '{entry.ModelType}' is already registered.");
        }

        ids.Clear();
        foreach (var kind in builder.FileAssets) {
            if (!ids.Add(kind.Id) || _fileAssets.Any(existing => existing.Id == kind.Id))
                throw new InvalidOperationException($"Duplicate asset kind '{kind.Id}'.");
        }

        ids.Clear();
        foreach (var source in builder.DriverSources) {
            var id = source.Descriptor.Id;
            if (!ids.Add(id) || _driverSources.ContainsKey(id))
                throw new InvalidOperationException($"Duplicate driver source '{id}'.");
        }

        builder.Published = true;
        foreach (var entry in entries) {
            entry.Published = true;
            _byId.Add(entry.Id, entry);
            _byType.Add(entry.ModelType, entry);
        }
        foreach (var (type, factory) in builder.Services)
            _services.Add(type, factory);
        _sceneMigrations += builder.SceneMigration;
        _fileAssets.AddRange(builder.FileAssets);
        _fileScenes.AddRange(builder.FileScenes);
        _previewLoaders.AddRange(builder.PreviewLoaders);
        foreach (var source in builder.DriverSources)
            _driverSources.Add(source.Descriptor.Id, source);
    }
}
