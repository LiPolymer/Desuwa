using System;
using Avalonia.Input;

namespace Desuwa.Editor;

internal sealed record PrefabDragData(Guid PrefabId, string Name);

internal static class PrefabDrag {
    internal static DataFormat<PrefabDragData> Format { get; } =
        DataFormat.CreateInProcessFormat<PrefabDragData>("Desuwa.PrefabDrag");

    internal static PrefabDragData? Read(IDataTransfer data) =>
        data.TryGetValue(Format) is { PrefabId: var id } value && id != Guid.Empty ? value : null;
}
