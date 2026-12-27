using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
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
    internal static readonly ModelField<Orientation> OrientationField = new(
        "orientation", "排列方向",
        Properties.Enum(
            (Orientation.Vertical, "垂直"),
            (Orientation.Horizontal, "水平")),
        Orientation.Vertical);
    internal static readonly ModelField<double> SpacingField = new(
        "spacing", "间距",
        Properties.Length.WithRange(0, Layouts.MaxSpacing).WithUnit("DIP"), 8.0,
        drivable: true);
    internal static readonly ModelField<StackCrossAlignment> CrossAlignmentField = new(
        "crossAlignment", "交叉轴对齐",
        Properties.Enum(
            (StackCrossAlignment.Stretch, "拉伸"),
            (StackCrossAlignment.Start, "起点"),
            (StackCrossAlignment.Center, "居中"),
            (StackCrossAlignment.End, "终点")),
        StackCrossAlignment.Stretch);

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

internal static class StackCrossEditor {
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

    internal static Control Create(IReadOnlyList<StackArrangement> targets, CancellationToken lifetime) {
        var lastOrientation = targets[0].Orientation;
        bool mixedOrientation = targets.Count > 1 && targets.Any(t => t.Orientation != lastOrientation);
        bool mixedCross = targets.Count > 1 && targets.Any(t => t.CrossAlignment != targets[0].CrossAlignment);
        var cross = new SegmentedChoice(lastOrientation == Orientation.Vertical ? HorizontalCrossOptions : VerticalCrossOptions) {
            SelectedIndex = mixedCross ? -1 : Array.IndexOf(CrossAlignments, targets[0].CrossAlignment)
        };
        cross.SelectionChanged += index => {
            if (index >= 0 && index < CrossAlignments.Length) {
                var value = CrossAlignments[index];
                foreach (var target in targets)
                    target.CrossAlignment = value;
            }
        };

        void Sync() {
            var orientation = targets[0].Orientation;
            bool oMixed = targets.Count > 1 && targets.Any(t => t.Orientation != orientation);
            if (!oMixed && lastOrientation != orientation) {
                lastOrientation = orientation;
                cross.SetOptions(orientation == Orientation.Vertical ? HorizontalCrossOptions : VerticalCrossOptions);
            }
            bool cMixed = targets.Count > 1 && targets.Any(t => t.CrossAlignment != targets[0].CrossAlignment);
            cross.SelectedIndex = cMixed ? -1 : Array.IndexOf(CrossAlignments, targets[0].CrossAlignment);
        }

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(StackArrangement.Orientation) or nameof(StackArrangement.CrossAlignment))
                Sync();
        }

        foreach (var target in targets)
            target.PropertyChanged += OnChanged;
        lifetime.Register(() => {
            foreach (var target in targets)
                target.PropertyChanged -= OnChanged;
        });

        var row = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("88,*"),
            ColumnSpacing = 8
        };
        row.Children.Add(new TextBlock { Text = "交叉轴对齐", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        Avalonia.Controls.Grid.SetColumn(cross, 1);
        row.Children.Add(cross);
        if (targets.Count == 1)
            Desuwa.Framework.Editing.FieldHost.Identify(row, targets[0], StackArrangement.CrossAlignmentField.Id);
        return row;
    }
}
