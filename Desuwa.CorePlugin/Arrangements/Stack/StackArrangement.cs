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

public enum StackCrossAlignment {
    Stretch,
    Start,
    Center,
    End
}

public sealed partial class StackArrangement : Arrangement {
    [ObservableProperty] public partial Orientation Orientation { get; set; } = Orientation.Vertical;
    [ObservableProperty] public partial double Spacing { get; set; } = 8;
    [ObservableProperty] public partial StackCrossAlignment CrossAlignment { get; set; } = StackCrossAlignment.Stretch;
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
        foreach (ElementHost child in Children)
            ApplyAlignment(child);
    }

    void ApplyAlignment(ElementHost child) {
        if (_layout.Orientation == Orientation.Vertical) {
            child.HorizontalAlignment = _layout.CrossAlignment switch {
                StackCrossAlignment.Start => HorizontalAlignment.Left,
                StackCrossAlignment.Center => HorizontalAlignment.Center,
                StackCrossAlignment.End => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Stretch
            };
            child.VerticalAlignment = VerticalAlignment.Stretch;
        } else {
            child.HorizontalAlignment = HorizontalAlignment.Stretch;
            child.VerticalAlignment = _layout.CrossAlignment switch {
                StackCrossAlignment.Start => VerticalAlignment.Top,
                StackCrossAlignment.Center => VerticalAlignment.Center,
                StackCrossAlignment.End => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Stretch
            };
        }
    }

    public void Attach(ElementHost child) => ApplyAlignment(child);

    public void Detach(ElementHost child) {
        child.ClearValue(HorizontalAlignmentProperty);
        child.ClearValue(VerticalAlignmentProperty);
    }

    public void Dispose() => _layout.PropertyChanged -= OnChanged;
}

internal sealed class StackInspector : LayoutInspector<StackArrangement> {
    static readonly StackCrossAlignment[] CrossAlignments = [
        StackCrossAlignment.Stretch, StackCrossAlignment.Start, StackCrossAlignment.Center, StackCrossAlignment.End
    ];

    readonly ComboBox _direction = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "垂直", "水平" }
    };
    readonly ComboBox _cross = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "拉伸", "起始", "居中", "末尾" }
    };
    readonly FANumberBox _spacing;

    public StackInspector() {
        AutomationProperties.SetName(_direction, "排列方向");
        AutomationProperties.SetName(_cross, "交叉轴对齐");
        _direction.SelectionChanged += (_, _) => {
            if (Editing is { } target && _direction.SelectedIndex >= 0)
                target.Orientation = _direction.SelectedIndex == 0 ? Orientation.Vertical : Orientation.Horizontal;
        };
        _cross.SelectionChanged += (_, _) => {
            if (Editing is { } target && _cross.SelectedIndex >= 0)
                target.CrossAlignment = CrossAlignments[_cross.SelectedIndex];
        };
        _spacing = SpacingField(static (layout, value) => layout.Spacing = value);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = {
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "排列方向" }, _direction } },
                        _spacing
                    }
                },
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "交叉轴对齐" }, _cross } }
            }
        };
    }

    protected override void ShowValues(StackArrangement target) {
        _direction.SelectedIndex = target.Orientation == Orientation.Vertical ? 0 : 1;
        _cross.SelectedIndex = Array.IndexOf(CrossAlignments, target.CrossAlignment);
        _spacing.Value = target.Spacing;
    }
}
