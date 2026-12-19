using System;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;

namespace Desuwa.Services;

// Desktop sessions and gallery previews must resolve IDs against the same catalog.
internal sealed class AssetServices(AssetLibrary library) : IServiceProvider {
    readonly AssetPickerService _picker = new(library);
    internal AssetLibrary Library { get; } = library;

    public object? GetService(Type serviceType) =>
        serviceType == typeof(IFileResolver) || serviceType == typeof(AssetLibrary) ? Library :
        serviceType == typeof(IFilePickerService) ? _picker : null;
}
