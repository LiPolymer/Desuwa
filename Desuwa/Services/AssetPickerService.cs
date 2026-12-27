using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Services;

internal sealed partial class AssetPickerService(AssetLibrary library) : IFilePickerService, ICollectionPickerService {
    public Task<FileReference.Managed> ImportAsync(string path, FileSlotType type, CancellationToken token) =>
        AssetImport.ImportAsync(library, path, type, token);

    public async Task<Bitmap?> LoadThumbnailAsync(string path, FileSlotType type, CancellationToken token) {
        if (library.Kind(type, path) is not { } kind)
            return null;
        try {
            var bitmap = await Task.Run(() => kind.ThumbnailAsync(path, token), token).ConfigureAwait(false);
            if (token.IsCancellationRequested) {
                bitmap.Dispose();
                token.ThrowIfCancellationRequested();
            }
            return bitmap;
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or InvalidOperationException or ArgumentException or COMException) {
            return null;
        }
    }

    static void ConfigureDialogBounds(FAContentDialog dialog) {
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        dialog.Resources["ContentDialogMaxHeight"] = 840.0;
    }

    public async Task<ResourceReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token, ResourceCollection? current = null) {
        token.ThrowIfCancellationRequested();
        var width = Math.Clamp(owner.Bounds.Width - 96, 360, 600);
        var height = Math.Clamp(owner.Bounds.Height - 210, 320, 480);
        var fileSecondary = type.IsDirectory ? "浏览文件夹…" : "浏览本地…";
        var browser = new AssetBrowser(library, type);
        var dialog = new FAContentDialog {
            Title = $"从素材库选择{type.Name}",
            PrimaryButtonText = "选择", IsPrimaryButtonEnabled = false, DefaultButton = FAContentDialogButton.Primary,
            SecondaryButtonText = fileSecondary, CloseButtonText = "取消"
        };
        ConfigureDialogBounds(dialog);
        AssetBrowserCollections? collections = null;
        AssetPickerPanel? panel = null;
        bool PickingCollection() => panel?.SelectedIndex == 1;
        void UpdateSelection() {
            var pickingCollection = PickingCollection();
            dialog.IsPrimaryButtonEnabled = pickingCollection
                ? collections?.Selected != null : browser.Selection.Count == 1;
            dialog.SecondaryButtonText = pickingCollection ? "外部文件夹…" : fileSecondary;
        }
        browser.SelectionChanged += UpdateSelection;
        browser.Invoked += _ => dialog.Hide(FAContentDialogResult.Primary);
        if (type.Constraint?.CollectionMember is { } member) {
            collections = new AssetBrowserCollections(library, current, member, showFolderButton: false);
            collections.SelectionChanged += UpdateSelection;
            collections.Invoked += () => dialog.Hide(FAContentDialogResult.Primary);
            panel = new AssetPickerPanel(browser, collections, $"{member.Name}集合", current == null ? 0 : 1) {
                Width = width,
                Height = height
            };
            panel.SelectionChanged += _ => UpdateSelection();
            dialog.SecondaryButtonClick += async (_, e) => {
                if (!PickingCollection()) return;
                e.Cancel = true;
                await collections.ChooseFolderAsync();
            };
            dialog.Content = panel;
            UpdateSelection();
        } else {
            browser.Width = width;
            browser.Height = height;
            dialog.Content = browser;
        }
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
        if (result == FAContentDialogResult.Primary && PickingCollection()) return collections!.Selected;
        if (result != FAContentDialogResult.Primary || browser.Selection is not [var selected])
            return null;

        var location = library.Resolve(selected.Reference) ?? throw new IOException($"找不到素材：{selected.Name}");
        await type.ValidateAsync(location, token);
        await library.MarkUsedAsync(selected.Reference.AssetId, token);
        token.ThrowIfCancellationRequested();
        return selected.Reference;
    }
}
