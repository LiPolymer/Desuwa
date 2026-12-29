using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

/// <summary>
/// Plugin IDs are reserved. User content resolves from the scene bundle before the global library.
/// </summary>
internal sealed class ScopedAssetServices : IServiceProvider, IFileResolver, IPrefabResolver, IDisposable {
    SceneBundle? _bundle;
    readonly AssetLibrary _globalAssets;
    readonly PrefabLibrary _globalPrefabs;
    readonly AssetPickerService _picker;
    bool _disposed;

    internal SceneBundle? Bundle => _bundle;
    internal AssetLibrary GlobalAssets => _globalAssets;
    internal PrefabLibrary GlobalPrefabs => _globalPrefabs;

    public event Action<Guid>? PrefabChanged;

    readonly PluginRegistry _registry;
    readonly PrefabSerializer _reader;

    readonly IServiceProvider? _application;

    internal ScopedAssetServices(SceneBundle? bundle, AssetLibrary globalAssets, PrefabLibrary globalPrefabs,
        IServiceProvider? application = null) {
        _application = application;
        _registry = globalPrefabs.Registry;
        _reader = globalPrefabs.Serializer;
        _bundle = bundle;
        _globalAssets = globalAssets;
        _globalPrefabs = globalPrefabs;
        _picker = new AssetPickerService(globalAssets);

        _globalPrefabs.Changed += OnPrefabChanged;
        if (_bundle != null)
            _bundle.Prefabs.Changed += OnPrefabChanged;
    }

    internal SceneSession CreateEditorSession(SceneDocument document) =>
        SceneSession.CreateEditorWorkspace(document, _registry,
            WithParent(_application ?? throw new InvalidOperationException("预置编辑需要应用服务。")));

    internal IServiceProvider WithParent(IServiceProvider parent) => new AssetOverlay(this, parent);

    sealed class AssetOverlay(ScopedAssetServices assets, IServiceProvider parent) : IServiceProvider {
        public object? GetService(Type serviceType) => assets.GetService(serviceType) ?? parent.GetService(serviceType);
    }

    internal void AttachBundle(SceneBundle bundle) {
        if (ReferenceEquals(_bundle, bundle))
            return;
        if (_bundle != null)
            _bundle.Prefabs.Changed -= OnPrefabChanged;
        _bundle = bundle;
        _bundle.Prefabs.Changed += OnPrefabChanged;
    }

    void OnPrefabChanged(Guid id) {
        if (_disposed)
            return;
        if (Dispatcher.UIThread.CheckAccess()) {
            PrefabChanged?.Invoke(id);
            return;
        }
        Dispatcher.UIThread.Post(() => {
            if (!_disposed)
                PrefabChanged?.Invoke(id);
        });
    }

    public object? GetService(Type serviceType) {
        if (serviceType == typeof(IFileResolver) || serviceType == typeof(IPrefabResolver) || serviceType == typeof(ScopedAssetServices))
            return this;
        if (serviceType == typeof(AssetLibrary) || serviceType == typeof(IResourceCatalog))
            return _globalAssets;
        if (serviceType == typeof(PrefabLibrary))
            return _globalPrefabs;
        if (serviceType == typeof(IFilePickerService) || serviceType == typeof(ICollectionPickerService))
            return _picker;
        return null;
    }

    public string? Resolve(FileReference reference) {
        if (reference is FileReference.External ext)
            return ext.Path;
        if (_bundle?.Assets.Resolve(reference) is { } local)
            return local;
        return _globalAssets.Resolve(reference);
    }

    public string DisplayName(FileReference reference) {
        if (reference is FileReference.External ext)
            return Path.GetFileName(Path.TrimEndingDirectorySeparator(ext.Path));
        if (reference is FileReference.Managed managed && _bundle?.Assets.Find(managed.AssetId) != null)
            return _bundle.Assets.DisplayName(reference);
        return _globalAssets.DisplayName(reference);
    }

    public PrefabDocument? Resolve(Guid id) {
        if (_registry.FindPrefab(id) is { } plugin)
            return plugin.Load(_reader);
        return OwnerLibraryOf(id)?.Load(id, _reader);
    }

    internal async Task SaveModifierPrefab(ModifierPrefabDocument document) {
        var promoted = await PromotePrivateAssetsToGlobalAsync(document, _bundle, _globalAssets, _globalPrefabs, CancellationToken.None);
        _globalPrefabs.Save(promoted);
    }

    internal Guid SavePluginCopy(Guid id, string name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var source = _registry.FindPrefab(id) ?? throw new InvalidOperationException("找不到插件预置。");
        var copy = source.Load(_reader) with { Id = Guid.NewGuid(), Name = name.Trim() };
        _globalPrefabs.Save(copy);
        return copy.Id;
    }

    internal IEnumerable<PrefabEntryInfo> ListPrefabs() {
        foreach (var plugin in _registry.Prefabs)
            if (plugin.IsListed) yield return plugin.Info;
        if (_bundle != null)
            foreach (var row in _bundle.Prefabs.List())
                yield return DescribeRow(row, PrefabSource.SceneBundle);
        foreach (var row in _globalPrefabs.List())
            yield return DescribeRow(row, PrefabSource.GlobalLibrary);
    }

    static PrefabEntryInfo DescribeRow(PrefabIndexRow row, PrefabSource source) =>
        new(row.Id, row.Name, PrefabSerializer.ParseKind(row.Kind), source, row.Description, row.UpdatedAt);

    public PrefabEntryInfo? Describe(Guid id) {
        if (_registry.FindPrefab(id) is { } plugin)
            return plugin.Info;
        if (_bundle?.Prefabs.FindMeta(id) is { } local)
            return DescribeRow(local, PrefabSource.SceneBundle);
        return _globalPrefabs.FindMeta(id) is { } global ? DescribeRow(global, PrefabSource.GlobalLibrary) : null;
    }

    internal byte[]? ReadPrefabRawBytes(Guid id) =>
        _registry.FindPrefab(id) is { } plugin ? plugin.Snapshot.ToArray() : OwnerLibraryOf(id)?.ReadRawBytes(id);

    internal PrefabLibrary? OwnerLibraryOf(Guid id) {
        if (_globalPrefabs.Registry.FindPrefab(id) != null)
            return null;
        if (_bundle?.Prefabs.Exists(id) == true)
            return _bundle.Prefabs;
        if (_globalPrefabs.Exists(id))
            return _globalPrefabs;
        return null;
    }

    /// <summary>
    /// Recursively promotes a prefab and all nested scene-bundle prefabs it references
    /// (along with any private managed assets) into the global libraries.
    /// </summary>
    internal static async Task PromotePrefabClosureToGlobalAsync(
        Guid rootPrefabId,
        SceneBundle? bundle,
        AssetLibrary globalAssets,
        PrefabLibrary globalPrefabs,
        CancellationToken token) {
        if (bundle == null || rootPrefabId == Guid.Empty)
            return;

        var visited = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        var ordered = new List<PrefabDocument>();
        queue.Enqueue(rootPrefabId);
        visited.Add(rootPrefabId);

        while (queue.Count > 0) {
            token.ThrowIfCancellationRequested();
            var id = queue.Dequeue();
            if (globalPrefabs.Registry.FindPrefab(id) != null || bundle.Prefabs.Load(id) is not { } doc)
                continue;
            ordered.Add(doc);
            if (doc is ElementPrefabDocument element)
                EnqueueNestedPrefabIds(element.Content.Root, visited, queue);
        }

        // Save dependencies before parents so consumers never observe missing references.
        for (int i = ordered.Count - 1; i >= 0; i--) {
            token.ThrowIfCancellationRequested();
            var promoted = await PromotePrivateAssetsToGlobalAsync(ordered[i], bundle, globalAssets, globalPrefabs, token)
                .ConfigureAwait(false);
            globalPrefabs.Save(promoted);
        }
    }

    internal static async Task PromoteNestedPrefabsToGlobalAsync(
        ElementPrefabDocument rootPrefab,
        SceneBundle? bundle,
        AssetLibrary globalAssets,
        PrefabLibrary globalPrefabs,
        CancellationToken token) {
        if (bundle == null)
            return;
        var visited = new HashSet<Guid> { rootPrefab.Id };
        var queue = new Queue<Guid>();
        EnqueueNestedPrefabIds(rootPrefab.Content.Root, visited, queue);
        while (queue.Count > 0) {
            var nestedId = queue.Dequeue();
            await PromotePrefabClosureToGlobalAsync(nestedId, bundle, globalAssets, globalPrefabs, token)
                .ConfigureAwait(false);
        }
    }

    static void EnqueueNestedPrefabIds(Desuwa.Framework.Elements.Element element, HashSet<Guid> visited, Queue<Guid> queue) {
        if (element is PrefabElement pe && pe.PrefabId != Guid.Empty && visited.Add(pe.PrefabId))
            queue.Enqueue(pe.PrefabId);
        foreach (var modifier in element.Modifiers)
            if (modifier is PrefabModifier link && link.PrefabId != Guid.Empty && visited.Add(link.PrefabId))
                queue.Enqueue(link.PrefabId);
        if (element is Desuwa.Framework.Elements.IContainer container) {
            foreach (var child in container.Children)
                EnqueueNestedPrefabIds(child, visited, queue);
        }
    }

    /// <summary>
    /// Copies any scene-bundle-only managed assets referenced by <paramref name="prefab"/>
    /// into the global <see cref="AssetLibrary"/> and rewrites their IDs inside the prefab JSON.
    /// </summary>
    internal static async Task<T> PromotePrivateAssetsToGlobalAsync<T>(
        T prefab,
        SceneBundle? bundle,
        AssetLibrary globalAssets,
        PrefabLibrary serializerHost,
        CancellationToken token) where T : PrefabDocument {
        if (bundle == null)
            return prefab;

        var rawBytes = serializerHost.Serializer.Serialize(prefab);
        if (JsonNode.Parse(rawBytes) is not JsonObject rootNode)
            return prefab;

        var assetIds = new HashSet<AssetId>();
        CollectManagedAssetIds(rootNode["content"], assetIds);
        if (assetIds.Count == 0)
            return prefab;

        var remap = new Dictionary<Guid, FileReference.Managed>();
        foreach (var id in assetIds) {
            token.ThrowIfCancellationRequested();
            if (globalAssets.FindIncludingRemoved(id) != null)
                continue;
            if (bundle.Assets.FindIncludingRemoved(id) is not { } local)
                continue;
            var promoted = await globalAssets.ImportAsync(local.Path, token).ConfigureAwait(false);
            remap[id.Value] = promoted;
        }

        if (remap.Count == 0)
            return prefab;

        RewriteManagedAssetIds(rootNode["content"], remap);
        return (T)serializerHost.Serializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(rootNode));
    }

    internal static void CollectManagedAssetIds(JsonNode? node, HashSet<AssetId> ids) {
        if (node is JsonArray array) {
            foreach (var item in array)
                CollectManagedAssetIds(item, ids);
            return;
        }
        if (node is not JsonObject obj)
            return;
        if (obj.TryGetPropertyValue("$asset", out var idNode) &&
            idNode is JsonValue val && val.TryGetValue<string>(out var text) &&
            Guid.TryParse(text, out var id) && id != Guid.Empty) {
            ids.Add(new AssetId(id));
            return;
        }
        foreach (var pair in obj)
            CollectManagedAssetIds(pair.Value, ids);
    }

    internal static void RewriteManagedAssetIds(JsonNode? node, IReadOnlyDictionary<Guid, FileReference.Managed> remap) {
        if (node is JsonArray array) {
            foreach (var item in array)
                RewriteManagedAssetIds(item, remap);
            return;
        }
        if (node is not JsonObject obj)
            return;
        if (obj.TryGetPropertyValue("$asset", out var idNode) &&
            idNode is JsonValue val && val.TryGetValue<string>(out var text) &&
            Guid.TryParse(text, out var oldId) && remap.TryGetValue(oldId, out var target)) {
            obj["$asset"] = target.AssetId.ToString("D");
            if (obj.ContainsKey("extension"))
                obj["extension"] = target.Extension;
            return;
        }
        foreach (var pair in obj)
            RewriteManagedAssetIds(pair.Value, remap);
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _globalPrefabs.Changed -= OnPrefabChanged;
        if (_bundle != null)
            _bundle.Prefabs.Changed -= OnPrefabChanged;
    }
}
