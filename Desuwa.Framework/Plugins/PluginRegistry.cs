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
    delegate void StateCodec(object model, JsonObject data, DriverStateContext context, bool writing);

    readonly Func<object> _factory;
    StateCodec? _state;
    StateCodec? _placementState;
    List<GizmoRegistration>? _gizmos;
    List<ReferenceBinding>? _references;
    List<ReferenceBinding>? _placementReferences;
    List<DriverParameter>? _fields;
    List<DriverParameter>? _placementFields;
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
    public DriverSourceDescriptor? DriverDescriptor { get; internal set; }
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

    internal void AddField(DriverParameter field, bool placement) {
        ref var fields = ref (placement ? ref _placementFields : ref _fields);
        if (Published || fields?.Any(f => f.Id == field.Id) == true)
            throw new InvalidOperationException($"Cannot redefine field '{Id}.{field.Id}'.");
        (fields ??= []).Add(field);
    }

    public IReadOnlyList<DriverParameter> GetFields(bool placement = false) =>
        (placement ? _placementFields : _fields) is { } fields ? fields : [];

    internal void PrepareInspectors() {
        if (DriverDescriptor is { } driver) {
            driver.Parameters = [.. GetFields()];
            ValidateDriver();
            return;
        }
        AddDefault(_fields, false);
        AddDefault(_placementFields, true);

        void AddDefault(List<DriverParameter>? fields, bool placement) {
            if (fields == null || !fields.Any(f => f.ShowInInspector) || GetInspector(false, placement) != null) return;
            AddInspector(new(null, (targets, _) => InspectorMount.CreateFields((IDrivable)targets.Single(), fields)),
                placement, false);
        }
    }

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

    internal void AddState<T>(Action<T, JsonObject, DriverStateContext> write, Action<T, JsonObject, DriverStateContext> read, bool placement) where T : class {
        ref var codec = ref (placement ? ref _placementState : ref _state);
        if (Published || codec is not null)
            throw new InvalidOperationException($"Cannot redefine state for '{Id}'.");
        codec = (model, data, context, writing) => {
            try {
                (writing ? write : read)((T)model, data, context);
            } catch (Exception e) when (e is InvalidOperationException or FormatException or OverflowException
                                         or ArgumentException or KeyNotFoundException) {
                throw new JsonException($"Invalid state for '{Id}'.", e);
            }
        };
    }

    internal void WriteState(object model, JsonObject data, DriverStateContext context, bool placement = false) {
        if ((placement ? _placementState : _state) is { } write)
            write(model, data, context, true);
        else if (DriverDescriptor is { } descriptor) {
            foreach (var field in descriptor.Parameters) {
                if (field.Setter == null) continue;
                var value = field.Read((Driver)model);
                if (!field.Accepts(value)) throw new JsonException($"Invalid value for '{Id}.{field.Id}'.");
                data[field.Id] = DriverCodec.WriteValue(value, field.Default.Kind);
            }
        }
    }

    internal void ReadState(object model, JsonObject data, DriverStateContext context, bool placement = false) {
        if ((placement ? _placementState : _state) is { } read)
            read(model, data, context, false);
        else if (DriverDescriptor is { } descriptor) {
            foreach (var field in descriptor.Parameters) {
                if (field.Setter == null || !data.Remove(field.Id, out var node)) continue;
                var value = DriverCodec.ReadValue(node, field.Default.Kind);
                if (!field.Accepts(value)) throw new JsonException($"Invalid value for '{Id}.{field.Id}'.");
                field.Write((Driver)model, value);
            }
            if (data.Count != 0) throw new JsonException($"Unknown field '{data.First().Key}' on '{Id}'.");
        }
    }

    void ValidateDriver() {
        if (DriverDescriptor is not { } d) return;
        if (Id.StartsWith("core:", StringComparison.Ordinal) || d.Factory == null || string.IsNullOrWhiteSpace(d.Label))
            throw new InvalidOperationException($"Invalid driver registration '{Id}'.");
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (var field in d.Parameters)
            if (!keys.Add(field.Id)) throw new InvalidOperationException($"Duplicate field '{field.Id}' on '{Id}'.");
        foreach (var slot in GetDriverSlots()) {
            if (d.Parameters.Any(p => p.Id == slot.Id && p.Drivable)) continue;
            DriverParameter.ValidateKey(slot.Id);
            if (!keys.Add(slot.Id) || slot.ReadBase == null)
                throw new InvalidOperationException($"Driver slot '{Id}.{slot.Id}' needs a unique key and base getter.");
            d.Parameters = d.Parameters.Add(new(slot.Id, slot.Label, DriverValue.DefaultFor(slot.Kind),
                slot.Min, slot.Max, slot.SmallChange, DisplayScale: slot.DisplayScale, Drivable: true) {
                ShowInInspector = false, Getter = slot.ReadBase
            });
        }
        foreach (var stack in d.Stacks)
            if (!keys.Add(stack.Id)) throw new InvalidOperationException($"Duplicate stack '{stack.Id}' on '{Id}'.");
        if (d.TransparentStack is { } transparent && !d.Stacks.Any(s => s.Id == transparent))
            throw new InvalidOperationException($"Unknown transparent stack '{transparent}' on '{Id}'.");
    }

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
        var model = _factory();
        if (model is Driver driver) driver.Bind(DriverDescriptor!);
        return (T)model;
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
    readonly Dictionary<string, DriverSourceDescriptor> _driverSources = new(StringComparer.Ordinal);

    public IReadOnlyList<FileAssetKind> FileAssets => _fileAssets;
    public IReadOnlyList<FileSceneFactory> FileScenes => _fileScenes;
    public IReadOnlyDictionary<string, DriverSourceDescriptor> DriverSources => _driverSources;
    public DriverSourceDescriptor? FindDriverSource(string id) => _driverSources.GetValueOrDefault(id);

    public async Task PreparePreviewAsync(SceneSession session, CancellationToken token) {
        foreach (var load in _previewLoaders)
            await load(session, token);
    }

    internal PluginRegistry() { }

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
        var writer = new DriverStateContext(this);
        var reader = new DriverStateContext(this, [], clone: true);
        var bindings = new JsonObject();
        entry.WriteState(source, data, writer);
        writer.WriteDrivers(bindings, source);
        entry.ReadState(copy, data, reader);
        reader.ReadDrivers(bindings, copy);
        copy.IsEnabled = source.IsEnabled;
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
            entry.PrepareInspectors();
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

        builder.Published = true;
        foreach (var entry in entries) {
            entry.Published = true;
            _byId.Add(entry.Id, entry);
            _byType.Add(entry.ModelType, entry);
            if (entry.DriverDescriptor is { } descriptor) _driverSources.Add(entry.Id, descriptor);
        }
        foreach (var (type, factory) in builder.Services)
            _services.Add(type, factory);
        _sceneMigrations += builder.SceneMigration;
        _fileAssets.AddRange(builder.FileAssets);
        _fileScenes.AddRange(builder.FileScenes);
        _previewLoaders.AddRange(builder.PreviewLoaders);
    }
}
