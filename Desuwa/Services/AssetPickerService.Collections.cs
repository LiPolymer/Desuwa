using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Desuwa.Framework.Assets;
using Desuwa.Views;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Services;

internal sealed partial class AssetPickerService {
    public string Describe(ResourceCollection source) => library.Describe(source);

    public async Task<ResourceCollection?> PickCollectionAsync(TopLevel owner, ResourceConstraint constraint,
        ResourceCollection? current, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var browser = new AssetBrowserCollections(library, current, constraint) {
            Width = Math.Clamp(owner.Bounds.Width - 112, 260, 464),
            Height = Math.Clamp(owner.Bounds.Height - 232, 180, 448)
        };
        var dialog = new FAContentDialog {
            Title = $"选择{constraint.Name}集合", Content = browser,
            PrimaryButtonText = "选择", IsPrimaryButtonEnabled = false,
            DefaultButton = FAContentDialogButton.Primary, CloseButtonText = "取消"
        };
        browser.SelectionChanged += () => dialog.IsPrimaryButtonEnabled = browser.Selected != null;
        browser.Invoked += () => dialog.Hide(FAContentDialogResult.Primary);
        try {
            var result = await dialog.ShowAsync(owner).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return result == FAContentDialogResult.Primary ? browser.Selected : null;
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            dialog.Hide();
            throw;
        }
    }
}
