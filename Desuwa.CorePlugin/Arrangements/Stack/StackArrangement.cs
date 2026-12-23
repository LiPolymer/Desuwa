using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Stack;

public enum StackCrossAlignment {
    Stretch,
    Start,
    Center,
    End
}

public sealed partial class StackArrangement : Arrangement {
    internal static readonly ModelField<double> SpacingField = new("spacing", "间距", 8, 0, Layouts.MaxSpacing,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("spacing", "间距", 0, Layouts.MaxSpacing, "DIP", defaultAmount: 8));

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScrollAxes))]
    public partial Orientation Orientation { get; set; } = Orientation.Vertical;
    [ObservableProperty] public partial double Spacing { get; set; } = 8;
    [ObservableProperty] public partial StackCrossAlignment CrossAlignment { get; set; } = StackCrossAlignment.Stretch;

    public override ScrollAxes ScrollAxes =>
        Orientation == Orientation.Vertical ? ScrollAxes.Vertical : ScrollAxes.Horizontal;
}

// The host already maintains sibling order. A second set of indices would drift on source refresh.
internal sealed class StackArrangementPresenter : StackPanel, IArrangementPresenter {
    readonly StackArrangement _layout;
    readonly IDriverValues? _drivers;
    readonly IDisposable? _driverHandle;
    public Panel Panel => this;

    public StackArrangementPresenter(StackArrangement layout, ElementContext? context = null) {
        _layout = layout;
        layout.PropertyChanged += OnChanged;
        if (context != null)
            _drivers = context.BindDrivers(layout, values => Spacing = values.Get(StackArrangement.SpacingField, layout.Spacing), out _driverHandle);
        Apply();
    }

    void ApplySpacing() => Spacing = _drivers?.Get(StackArrangement.SpacingField, _layout.Spacing) ?? _layout.Spacing;

    void OnChanged(object? sender, PropertyChangedEventArgs args) {
        if (args.PropertyName == nameof(StackArrangement.Spacing))
            ApplySpacing();
        else if (args.PropertyName != nameof(Arrangement.ScrollAxes))
            Apply();
    }

    void Apply() {
        Orientation = _layout.Orientation;
        ApplySpacing();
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

    public void Dispose() {
        _driverHandle?.Dispose();
        _layout.PropertyChanged -= OnChanged;
    }
}

internal sealed class StackInspector : LayoutInspector<StackArrangement> {
    static readonly StackCrossAlignment[] CrossAlignments = [
        StackCrossAlignment.Start, StackCrossAlignment.Center, StackCrossAlignment.End, StackCrossAlignment.Stretch
    ];
    static readonly SegmentedOption[] HorizontalCrossOptions = [
        new("靠左", AlignmentIcons.HorizontalLeft),
        new("水平居中", AlignmentIcons.HorizontalCenter),
        new("靠右", AlignmentIcons.HorizontalRight),
        new("水平拉伸", AlignmentIcons.HorizontalStretch)
    ];
    static readonly SegmentedOption[] VerticalCrossOptions = [
        new("靠上", AlignmentIcons.VerticalTop),
        new("竖直居中", AlignmentIcons.VerticalCenter),
        new("靠下", AlignmentIcons.VerticalBottom),
        new("竖直拉伸", AlignmentIcons.VerticalStretch)
    ];

    readonly ComboBox _direction = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "垂直", "水平" }
    };
    readonly SegmentedChoice _cross = new(HorizontalCrossOptions);
    readonly ScrubNumber _spacing;
    Orientation _lastOrientation = Orientation.Vertical;

    public StackInspector() {
        AutomationProperties.SetName(_direction, "排列方向");
        _direction.SelectionChanged += (_, _) => {
            if (Editing is { } target && _direction.SelectedIndex >= 0)
                target.Orientation = _direction.SelectedIndex == 0 ? Orientation.Vertical : Orientation.Horizontal;
        };
        _cross.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < CrossAlignments.Length)
                target.CrossAlignment = CrossAlignments[index];
        };
        _spacing = SpacingField("间距（DIP）", static (layout, value) => layout.Spacing = value);

        var crossRow = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 10
        };
        crossRow.Children.Add(new TextBlock { Text = "交叉轴对齐", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        Avalonia.Controls.Grid.SetColumn(_cross, 1);
        crossRow.Children.Add(_cross);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                InspectorFieldPair.Create(_direction, new DriverField(StackArrangement.SpacingField.Id, _spacing), firstLabel: "排列方向"),
                crossRow
            }
        };
    }

    protected override void ShowValues(StackArrangement target) {
        _direction.SelectedIndex = target.Orientation == Orientation.Vertical ? 0 : 1;
        if (_lastOrientation != target.Orientation) {
            _lastOrientation = target.Orientation;
            _cross.SetOptions(target.Orientation == Orientation.Vertical ? HorizontalCrossOptions : VerticalCrossOptions);
        }
        _cross.SelectedIndex = Array.IndexOf(CrossAlignments, target.CrossAlignment);
        _spacing.Value = target.Spacing;
    }
}
