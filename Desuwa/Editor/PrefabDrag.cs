using System;
using System.Threading.Tasks;
using Avalonia.Input;

namespace Desuwa.Editor;

internal readonly record struct PrefabDragData(Guid PrefabId, string Name);

internal static class PrefabDrag {
    static PrefabDragData? _active;

    internal static async Task StartAsync(PointerPressedEventArgs press, Guid prefabId, string name) {
        _active = new PrefabDragData(prefabId, name);
        try {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText($"desuwa-prefab:{prefabId:D}"));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);
        } finally {
            _active = null;
        }
    }

    internal static PrefabDragData? Read(IDataTransfer data) =>
        _active is { } current && data.Contains(DataFormat.Text) ? current : null;
}
