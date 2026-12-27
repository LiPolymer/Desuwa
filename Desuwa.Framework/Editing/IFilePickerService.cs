using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Editing;

public interface IFilePickerService {
    Task<ResourceReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token, ResourceCollection? current = null);
    Task<FileReference.Managed> ImportAsync(string path, FileSlotType type, CancellationToken token);
    Task<Bitmap?> LoadThumbnailAsync(string path, FileSlotType type, CancellationToken token) => Task.FromResult<Bitmap?>(null);
}
