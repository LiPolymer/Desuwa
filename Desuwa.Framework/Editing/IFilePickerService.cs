using Avalonia.Controls;
using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Editing;

public interface IFilePickerService {
    Task<FileReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token);
    Task<FileReference.Managed> ImportAsync(string path, FileSlotType type, CancellationToken token);
}
