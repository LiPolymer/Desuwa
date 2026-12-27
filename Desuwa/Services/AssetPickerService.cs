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

    public async Task<ResourceReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token, ResourceCollection? current = null) {
        token.ThrowIfCancellationRequested();
        var browser = new AssetBrowser(library, type) {
            Width = Math.Clamp(owner.Bounds.Width - 112, 280, 464),
            Height = Math.Clamp(owner.Bounds.Height - 232, 180, 448)
        };
        var dialog = new FAContentDialog {
            Title = $"从素材库选择{type.Name}",
            PrimaryButtonText = "选择", IsPrimaryButtonEnabled = false, DefaultButton = FAContentDialogButton.Primary,
            SecondaryButtonText = type.IsDirectory ? "浏览文件夹…" : "浏览本地…", CloseButtonText = "取消"
        };
        AssetBrowserCollections? collections = null;
        TabControl? tabs = null;
        bool PickingCollection() => tabs?.SelectedIndex == 1;
        void UpdateSelection() => dialog.IsPrimaryButtonEnabled = PickingCollection()
            ? collections?.Selected != null : browser.Selection.Count == 1;
        browser.SelectionChanged += UpdateSelection;
        browser.Invoked += _ => dialog.Hide(FAContentDialogResult.Primary);
        if (type.Constraint?.CollectionMember is { } member) {
            collections = new AssetBrowserCollections(library, current, member);
            collections.SelectionChanged += UpdateSelection;
            collections.Invoked += () => dialog.Hide(FAContentDialogResult.Primary);
            tabs = new TabControl {
                Width = browser.Width, Height = browser.Height,
                Items = {
                    new TabItem { Header = "文件", Content = browser },
                    new TabItem { Header = $"{member.Name}集合", Content = collections }
                },
                SelectedIndex = current == null ? 0 : 1
            };
            browser.Width = browser.Height = double.NaN;
            tabs.SelectionChanged += (_, _) => UpdateSelection();
            dialog.Content = tabs;
        }

        dialog.Content ??= browser;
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
