using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Plugins;

public sealed class PluginRegistry {
    readonly Dictionary<string, ModelRegistration> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<Type, ModelRegistration> _byType = [];
    readonly Dictionary<Type, ServiceRegistration> _services = [];
    readonly List<FileAssetKind> _fileAssets = [];
    readonly Dictionary<string, ResourceConstraint> _constraints = new(StringComparer.Ordinal);
    public IReadOnlyCollection<ResourceConstraint> ResourceConstraints => _constraints.Values;
    public ResourceConstraint? FindConstraint(string id) => _constraints.GetValueOrDefault(id);
    public FileSlotType? ResourceSlot(ResourceConstraint constraint) => FindConstraint(constraint.Id) is { Member: null } type ? type.Files : null;
    readonly List<FileSceneFactory> _fileScenes = [];
    readonly List<CollectionSceneFactory> _collectionScenes = [];
    public IReadOnlyList<CollectionSceneFactory> CollectionScenes => _collectionScenes;
    readonly List<Func<SceneSession, CancellationToken, Task>> _previewLoaders = [];
    readonly List<Func<IDiagnosticsProbe>> _diagnosticsProbes = [];
    readonly List<PageRegistration> _pages = [];
    readonly Dictionary<string, PageRegistration> _pagesById = new(StringComparer.Ordinal);
    readonly Dictionary<string, Func<PageContext, Avalonia.Controls.Control>> _pluginSettings = new(StringComparer.Ordinal);
    readonly Dictionary<string, DriverRegistration> _drivers = new(StringComparer.Ordinal);

    readonly Dictionary<Guid, PluginPrefab> _prefabs = [];
    public IReadOnlyCollection<PluginPrefab> Prefabs => _prefabs.Values;
    public PluginPrefab? FindPrefab(Guid id) => _prefabs.GetValueOrDefault(id);

    public ElementCatalogEntry? CatalogFor(Element element) => element is PrefabElement link
        ? FindPrefab(link.PrefabId)?.ElementCatalog : this[element].Catalog;

    public ModifierCatalogEntry? CatalogFor(Modifier modifier) => modifier is PrefabModifier link
        ? FindPrefab(link.PrefabId)?.ModifierCatalog : this[modifier].Catalog;

    public IEnumerable<ElementCatalogEntry> ElementCatalog {
        get {
            foreach (var entry in _byId.Values)
                if (entry is ElementRegistration { Catalog: { } item })
                    yield return item;
            foreach (var prefab in Prefabs)
                if (prefab.ElementCatalog is { } item)
                    yield return item;
        }
    }

    public IReadOnlyList<FileAssetKind> FileAssets => _fileAssets;
    public IReadOnlyList<FileSceneFactory> FileScenes => _fileScenes;
    public IReadOnlyList<PageRegistration> Pages => _pages;
    public PageRegistration? FindPage(string id) => _pagesById.GetValueOrDefault(id);
    public Func<PageContext, Avalonia.Controls.Control>? FindPluginSettings(string pluginId) => _pluginSettings.GetValueOrDefault(pluginId);
    public IReadOnlyDictionary<string, DriverRegistration> Drivers => _drivers;
    public DriverRegistration? FindDriver(string id) => _drivers.GetValueOrDefault(id);

    public async Task PreparePreviewAsync(SceneSession session, CancellationToken token) {
        foreach (var load in _previewLoaders)
            await load(session, token);
    }

    public IReadOnlyList<IDiagnosticsProbe> CreateDiagnosticsProbes() {
        if (_diagnosticsProbes.Count == 0)
            return [];
        var probes = new List<IDiagnosticsProbe>(_diagnosticsProbes.Count);
        try {
            foreach (var factory in _diagnosticsProbes) {
                var probe = factory() ?? throw new InvalidOperationException("Diagnostics probe factory returned null.");
                probes.Add(probe);
            }
            return probes;
        } catch {
            for (int i = probes.Count - 1; i >= 0; i--)
                probes[i].Dispose();
            throw;
        }
    }

    public ServiceContainer CreateServiceScope(ServiceScope scope, IServiceProvider? parent = null) =>
        new(this, scope, parent);

    internal PluginRegistry() { }

    public IReadOnlyCollection<ModelRegistration> Registrations => _byId.Values;
    public ModelRegistration this[string id] => _byId[id];
    public ModelRegistration this[Type modelType] => _byType[modelType];
    public ElementRegistration this[Element model] => (ElementRegistration)_byType[model.GetType()];
    public ArrangementRegistration this[Arrangement model] => (ArrangementRegistration)_byType[model.GetType()];
    public ModifierRegistration this[Modifier model] => (ModifierRegistration)_byType[model.GetType()];
    public DriverRegistration this[Driver model] => (DriverRegistration)_byType[model.GetType()];

    /// <summary>Creates a registered model instance. Plugin drivers must be created through this method or <see cref="DriverRegistration.Create()"/>.</summary>
    public T Create<T>() where T : class, IDrivable =>
        _byType.TryGetValue(typeof(T), out var entry) && entry is IModelFactory factory
            ? (T)factory.Create()
            : throw new InvalidOperationException($"No factory registered for '{typeof(T)}'.");

    public void SelectArrangement(IContainer container, ArrangementRegistration entry) {
        if (entry.ArrangementName == null || this[entry.ModelType] != entry)
            throw new ArgumentException("Unknown arrangement.", nameof(entry));
        var previous = container.Arrangement;
        if (previous.GetType() == entry.ModelType)
            return;
        var children = container.Children;
        children.PrepareChange();
        children.Remember(previous);
        var next = children.Placements.Keys.FirstOrDefault(layout => layout.GetType() == entry.ModelType)
            ?? entry.Create();
        children.Remember(next);
        container.Arrangement = next;
    }

    public string ModifierName(Modifier model) {
        if (model is MissingModifier missing)
            return missing.OriginalType;
        var entry = this[model];
        return CatalogFor(model)?.Name ?? entry.InspectorTitle ?? entry.Id;
    }

    // Add/duplicate must respect the instance limit even when the first copy is off.
    // For an already attached stack, only the first enabled instance can run.
    internal static string? HostIssue(Element element, ModifierRegistration entry) {
        if (entry.ModelType == typeof(MissingModifier))
            return "缺少提供此修饰器的插件。";
        if (entry.ModifierRequirements != null) {
            foreach (var requirement in entry.ModifierRequirements) {
                if (requirement(element) is { } issue)
                    return issue;
            }
        }
        return null;
    }

    public string? ModifierIssue(Element element, ModifierRegistration entry, Modifier? existing = null) {
        if (HostIssue(element, entry) is { } issue)
            return issue;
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
        var entry = this[source];
        var copy = entry.Create();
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

    public ModelRegistration? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Enumerates the declared service contracts without resolving or constructing instances.</summary>
    public IEnumerable<(Type Contract, ServiceScope Scope, bool Owned)> GetPluginServices(string pluginId) {
        foreach (var (type, service) in _services)
            if (service.PluginId == pluginId) yield return (type, service.Scope, service.Owned);
    }

    internal bool TryGetService(Type type, out ServiceRegistration registration) =>
        _services.TryGetValue(type, out registration);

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
            entry.Prepare();
            if (_byId.ContainsKey(entry.Id) || !ids.Add(entry.Id))
                throw new InvalidOperationException($"Duplicate registration ID '{entry.Id}'.");
            if (_byType.ContainsKey(entry.ModelType) || !types.Add(entry.ModelType))
                throw new InvalidOperationException($"Model type '{entry.ModelType}' is already registered.");
        }

        foreach (var prefab in builder.Prefabs) {
            if (!ids.Add(prefab.Info.PluginKey!) || _prefabs.ContainsKey(prefab.Info.Id))
                throw new InvalidOperationException($"Duplicate prefab '{prefab.Info.PluginKey}'.");
        }

        ids.Clear();
        foreach (var constraint in builder.Constraints)
            if (!ids.Add(constraint.Id) || _constraints.ContainsKey(constraint.Id))
                throw new InvalidOperationException($"Duplicate resource constraint '{constraint.Id}'.");
        ids.Clear();
        foreach (var kind in builder.FileAssets) {
            if (!ids.Add(kind.Id) || _fileAssets.Any(existing => existing.Id == kind.Id))
                throw new InvalidOperationException($"Duplicate asset kind '{kind.Id}'.");
        }
        ids.Clear();
        foreach (var page in builder.Pages) {
            page.Prepare();
            if (!ids.Add(page.Id) || _pagesById.ContainsKey(page.Id))
                throw new InvalidOperationException($"Duplicate page ID '{page.Id}'.");
        }

        builder.Published = true;
        foreach (var entry in entries) {
            entry.PluginId = builder.PluginId;
            entry.Publish();
            _byId.Add(entry.Id, entry);
            _byType.Add(entry.ModelType, entry);
            if (entry is DriverRegistration driver) _drivers.Add(entry.Id, driver);
        }
        foreach (var (type, registration) in builder.Services)
            _services.Add(type, registration);
        foreach (var prefab in builder.Prefabs)
            _prefabs.Add(prefab.Id, new PluginPrefab(prefab, this));
        _fileAssets.AddRange(builder.FileAssets);
        foreach (var constraint in builder.Constraints)
            _constraints.Add(constraint.Id, constraint);
        _fileScenes.AddRange(builder.FileScenes);
        _collectionScenes.AddRange(builder.CollectionScenes);
        _previewLoaders.AddRange(builder.PreviewLoaders);
        _diagnosticsProbes.AddRange(builder.DiagnosticsProbes);
        if (builder.SettingsFactory != null)
            _pluginSettings[builder.PluginId] = builder.SettingsFactory;
        if (builder.Pages.Count > 0) {
            foreach (var page in builder.Pages) {
                page.Published = true;
                _pagesById.Add(page.Id, page);
                _pages.Add(page);
            }
            _pages.Sort(static (a, b) => {
                int c = a.Placement.CompareTo(b.Placement);
                if (c != 0) return c;
                c = a.Order.CompareTo(b.Order);
                if (c != 0) return c;
                c = StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a.Id, b.Id);
            });
        }
    }
}
