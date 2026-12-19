using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Services;

internal sealed class AssetPickerService(AssetLibrary library) : IFilePickerService {
    public Task<FileReference.Managed> ImportAsync(string path, FileSlotType type, CancellationToken token) =>
        AssetImport.ImportAsync(library, path, type, token);

    public async Task<FileReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        // Filter the catalog in memory. Directory slots inspect their members only on selection.
        var matches = library.Entries.Where(entry => entry.IsDirectory == type.IsDirectory &&
            (entry.IsDirectory || library.Resolve(entry.Reference) is { } path && type.Accepts(path))).ToArray();
        if (matches.Length == 0)
            return await FilePicker.PickLocalAsync(owner, type, token);

        var search = new TextBox { PlaceholderText = "按名称搜索素材", IsVisible = matches.Length > 1 };
        var empty = new TextBlock { Text = "没有匹配的素材", Opacity = 0.75, IsVisible = false };
        var list = new ListBox {
            ItemsSource = matches, ItemTemplate = ItemTemplate,
            MaxHeight = Math.Clamp(owner.Bounds.Height - 240, 80, 300)
        };
        AutomationProperties.SetName(search, "按名称搜索素材");
        AutomationProperties.SetName(list, "素材库");
        var dialog = new FAContentDialog {
            Title = $"从素材库选择{type.Name}",
            Content = new StackPanel { Spacing = 8, Children = { search, list, empty } },
            PrimaryButtonText = "选择", IsPrimaryButtonEnabled = false, DefaultButton = FAContentDialogButton.Primary,
            SecondaryButtonText = type.IsDirectory ? "浏览文件夹…" : "浏览本地…", CloseButtonText = "取消"
        };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is AssetEntry;
        search.TextChanging += (_, _) => {
            var query = search.Text?.Trim();
            var filtered = string.IsNullOrEmpty(query) ? matches
                : matches.Where(entry => entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.SelectedIndex = -1;
            list.ItemsSource = filtered;
            empty.IsVisible = filtered.Length == 0;
        };

        FAContentDialogResult result;
        try {
            result = await dialog.ShowAsync(owner).WaitAsync(token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            dialog.Hide();
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (result == FAContentDialogResult.Secondary)
            return await FilePicker.PickLocalAsync(owner, type, token);
        if (result != FAContentDialogResult.Primary || list.SelectedItem is not AssetEntry selected)
            return null;

        var location = library.Resolve(selected.Reference) ?? throw new IOException($"找不到素材：{selected.Name}");
        await type.ValidateAsync(location, token);
        token.ThrowIfCancellationRequested();
        return selected.Reference;
    }

    static readonly FuncDataTemplate<AssetEntry> ItemTemplate = new((entry, _) => {
        // ListBox clears recycled containers while the search results change.
        if (entry == null)
            return null;
        var label = new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(label, $"{entry.Name}\n{entry.Reference.AssetId:D}");
        return label;
    });
}
