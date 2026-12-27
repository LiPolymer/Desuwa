using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public interface ICollectionPickerService {
    string Describe(ResourceCollection source);
    Task<ResourceCollection?> PickCollectionAsync(TopLevel owner, ResourceConstraint constraint, ResourceCollection? current, CancellationToken token);
}

public static class CollectionPicker {
    public static Task<ResourceCollection?> PickAsync(TopLevel owner, IServiceProvider services, ResourceConstraint constraint,
        CancellationToken token) => services.Require<ICollectionPickerService>().PickCollectionAsync(owner, constraint, null, token);

    internal static Control Create(IPropertyBinding binding, ResourceConstraint constraint, EditorBuildContext context) {
        var picker = context.Services?.Get<ICollectionPickerService>();
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !binding.IsReadOnly && picker != null };
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        void Sync() {
            label.Text = binding.IsMixed ? "— 混合值 —" : binding.ValueObject is ResourceCollection current
                ? picker?.Describe(current) : $"选择{constraint.Name}集合…";
            ToolTip.SetTip(button, label.Text);
            error.IsVisible = false;
        }
        button.Click += async (_, _) => {
            if (TopLevel.GetTopLevel(button) is not { } owner || picker == null) return;
            try {
                if (await picker.PickCollectionAsync(owner, constraint, binding.ValueObject as ResourceCollection, context.Lifetime) is { } source
                    && !context.Lifetime.IsCancellationRequested) binding.SetObject(source);
            } catch (OperationCanceledException) when (context.Lifetime.IsCancellationRequested) {
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        };
        binding.Changed += Sync;
        Sync();
        return new StackPanel { Spacing = 4, Children = { button, error } };
    }
}
