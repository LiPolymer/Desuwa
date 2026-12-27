using System;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Services;

// Desktop sessions and gallery previews must resolve IDs against the same catalog.
internal sealed class AssetServices : IServiceProvider {
    readonly AssetPickerService _picker;
    internal AssetLibrary Library { get; }
    internal PrefabLibrary Prefabs { get; }

    internal AssetServices(AssetLibrary library, PluginRegistry registry) {
        Library = library;
        Prefabs = new PrefabLibrary(library.BaseDirectory, registry);
        _picker = new AssetPickerService(library);
    }

    public object? GetService(Type serviceType) =>
        serviceType == typeof(IFileResolver) || serviceType == typeof(IResourceCatalog) || serviceType == typeof(AssetLibrary) ? Library :
        serviceType == typeof(PrefabLibrary) ? Prefabs :
        serviceType == typeof(IFilePickerService) || serviceType == typeof(ICollectionPickerService) ? _picker :
        serviceType == typeof(AssetServices) ? this : null;
}
