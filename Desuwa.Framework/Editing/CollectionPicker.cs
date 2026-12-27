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

public sealed class CollectionPicker : StackPanel {
    readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _error = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap };
    readonly Button _button;
    readonly ICollectionPickerService? _picker;
    readonly ResourceConstraint _constraint;
    readonly CancellationToken _lifetime;
    ResourceCollection? _value;
    public event Action<ResourceCollection>? ValueChanged;

    public CollectionPicker(IServiceProvider? services, ResourceConstraint constraint, CancellationToken lifetime = default) {
        _constraint = constraint;
        _lifetime = lifetime;
        _picker = services?.Get<ICollectionPickerService>();
        _button = new Button { Content = _label, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = _picker != null };
        _button.Click += Pick;
        Spacing = 4;
        Children.Add(_button);
        Children.Add(_error);
        SetValue(null);
    }

    public void SetValue(ResourceCollection? source, bool mixed = false) {
        _value = source;
        _label.Text = mixed ? "— 混合值 —" : source != null && _picker != null ? _picker.Describe(source) : $"选择{_constraint.Name}集合…";
        ToolTip.SetTip(_button, _label.Text);
        _error.IsVisible = false;
    }

    async void Pick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) {
        if (TopLevel.GetTopLevel(this) is not { } owner || _picker == null) return;
        try {
            if (await _picker.PickCollectionAsync(owner, _constraint, _value, _lifetime) is { } source && !_lifetime.IsCancellationRequested)
                ValueChanged?.Invoke(source);
        } catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) {
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            _error.Text = ex.Message;
            _error.IsVisible = true;
        }
    }
    public static Task<ResourceCollection?> PickAsync(TopLevel owner, IServiceProvider services, ResourceConstraint constraint,
        CancellationToken token) => services.Require<ICollectionPickerService>().PickCollectionAsync(owner, constraint, null, token);

    internal static Control Create(IPropertyBinding binding, ResourceConstraint constraint, EditorBuildContext context) {
        var picker = new CollectionPicker(context.Services, constraint, context.Lifetime) { IsEnabled = !binding.IsReadOnly };
        void Sync() => picker.SetValue(binding.ValueObject as ResourceCollection, binding.IsMixed);
        picker.ValueChanged += source => binding.SetObject(source);
        binding.Changed += Sync;
        Sync();
        return picker;
    }
}
