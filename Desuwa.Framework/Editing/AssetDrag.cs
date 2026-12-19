using Avalonia.Input;
using Desuwa.Framework.Assets;

namespace Desuwa.Framework.Editing;

public static class AssetDrag {
    public static DataFormat<FileReference.Managed> Format { get; } =
        DataFormat.CreateInProcessFormat<FileReference.Managed>("Desuwa.Asset");

    public static FileReference.Managed? Read(IDataTransfer transfer) =>
        transfer.Contains(Format) && transfer.Items.Count == 1 ? transfer.TryGetValue(Format) : null;
}