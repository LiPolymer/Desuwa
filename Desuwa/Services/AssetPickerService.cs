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

    public async Task<FileReference?> PickAsync(TopLevel owner, FileSlotType type, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var browser = new AssetBrowser(library, type) {
            Width = Math.Clamp(owner.Bounds.Width - 112, 280, 464),
            Height = Math.Clamp(owner.Bounds.Height - 232, 180, 448)
        };
        var dialog = new FAContentDialog {
            Title = $"从素材库选择{type.Name}", Content = browser,
            PrimaryButtonText = "选择", IsPrimaryButtonEnabled = false, DefaultButton = FAContentDialogButton.Primary,
            SecondaryButtonText = type.IsDirectory ? "浏览文件夹…" : "浏览本地…", CloseButtonText = "取消"
        };
        browser.SelectionChanged += () => dialog.IsPrimaryButtonEnabled = browser.Selection.Count == 1;
        browser.Invoked += _ => dialog.Hide(FAContentDialogResult.Primary);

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
        if (result != FAContentDialogResult.Primary || browser.Selection is not [var selected])
            return null;

        var location = library.Resolve(selected.Reference) ?? throw new IOException($"找不到素材：{selected.Name}");
        await type.ValidateAsync(location, token);
        await library.MarkUsedAsync(selected.Reference.AssetId, token);
        token.ThrowIfCancellationRequested();
        return selected.Reference;
    }
}
