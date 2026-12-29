using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Desuwa.Framework.Assets;
using Desuwa.Services;
using Microsoft.Extensions.Logging;

namespace Desuwa.ViewModels;

public sealed partial class GalleryViewModel {
    async Task SeedCoverAsync(string id, string path, FileSlotType type) {
        try {
            if (Directory.Exists(path)) {
                var folder = new FileSlotType(type.Name, type);
                var first = await Task.Run(() => folder.Scan(path).FirstOrDefault());
                if (first == null) return;
                path = first;
            }
            using var bitmap = await new AssetPickerService(_assets).LoadThumbnailAsync(path, type, default);
            if (bitmap == null) return;
            var png = await Task.Run(() => SceneCoverService.Encode(bitmap));
            Covers.Seed(id, png);
        } catch (Exception ex) {
            AppLogging.CreateLogger<GalleryViewModel>().LogWarning(ex, "Could not load initial cover for {SceneId}", id);
        }
    }
}
