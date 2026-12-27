using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Elements.Folder;

namespace Desuwa.CorePlugin.Elements.Shortcut;

internal static class ShortcutInspector {
    internal static Control BuildPickButtons(ShortcutElement target, CancellationToken lifetime) {
        var pickFile = new Button { Content = "选择文件…", HorizontalAlignment = HorizontalAlignment.Stretch };
        var pickFolder = new Button { Content = "选择文件夹…", HorizontalAlignment = HorizontalAlignment.Stretch };

        pickFile.Click += async (_, _) => {
            if (TopLevel.GetTopLevel(pickFile) is not { } owner)
                return;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "选择文件或应用", AllowMultiple = false
            });
            using var file = files.FirstOrDefault();
            if (file?.TryGetLocalPath() is { } path && !lifetime.IsCancellationRequested)
                target.Target = path;
        };
        pickFolder.Click += async (_, _) => {
            if (TopLevel.GetTopLevel(pickFolder) is not { } owner)
                return;
            var path = await FolderInspector.PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested)
                target.Target = path;
        };

        return new UniformGrid { Columns = 2, ColumnSpacing = 8, Children = { pickFile, pickFolder } };
    }
}
