using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Arrangements.Stack;

public sealed partial class StackArrangement : Arrangement {
    [ObservableProperty] public partial Orientation Orientation { get; set; } = Orientation.Vertical;
    [ObservableProperty] public partial double Spacing { get; set; } = 8;
}

// The host already maintains sibling order. A second set of indices would drift on source refresh.
internal sealed class StackArrangementPresenter : StackPanel, IArrangementPresenter {
    readonly StackArrangement _layout;
    public Panel Panel => this;

    public StackArrangementPresenter(StackArrangement layout) {
        _layout = layout;
        layout.PropertyChanged += OnChanged;
        Apply();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs args) => Apply();

    void Apply() {
        Orientation = _layout.Orientation;
        Spacing = _layout.Spacing;
    }

    public void Attach(ElementHost child) {
        // StackPanel allocates the desired length and the full cross-axis span.
        child.HorizontalAlignment = HorizontalAlignment.Stretch;
        child.VerticalAlignment = VerticalAlignment.Stretch;
    }

    public void Detach(ElementHost child) {
        child.ClearValue(HorizontalAlignmentProperty);
        child.ClearValue(VerticalAlignmentProperty);
    }

    public void Dispose() => _layout.PropertyChanged -= OnChanged;
}

internal sealed class StackInspector : LayoutInspector<StackArrangement> {
    readonly ComboBox _direction = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "垂直", "水平" }
    };
    readonly FANumberBox _spacing;

    public StackInspector() {
        AutomationProperties.SetName(_direction, "排列方向");
        _direction.SelectionChanged += (_, _) => {
            if (Editing is { } target && _direction.SelectedIndex >= 0)
                target.Orientation = _direction.SelectedIndex == 0 ? Orientation.Vertical : Orientation.Horizontal;
        };
        _spacing = SpacingField(static (layout, value) => layout.Spacing = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "排列方向" }, _direction } },
                _spacing
            }
        };
    }

    protected override void ShowValues(StackArrangement target) {
        _direction.SelectedIndex = target.Orientation == Orientation.Vertical ? 0 : 1;
        _spacing.Value = target.Spacing;
    }
}
