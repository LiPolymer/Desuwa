using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class AlignmentModifier : Modifier {
    internal static readonly ModelField<string> HorizontalField = new("horizontal", "水平对齐", "stretch",
        Choices: [
            new("stretch", "拉伸"),
            new("left", "靠左"),
            new("center", "居中"),
            new("right", "靠右")
        ],
        ShowInInspector: false);
    internal static readonly ModelField<string> VerticalField = new("vertical", "竖直对齐", "stretch",
        Choices: [
            new("stretch", "拉伸"),
            new("top", "靠上"),
            new("center", "居中"),
            new("bottom", "靠下")
        ],
        ShowInInspector: false);

    [ObservableProperty] public partial HorizontalAlignment Horizontal { get; set; } = HorizontalAlignment.Stretch;
    [ObservableProperty] public partial VerticalAlignment Vertical { get; set; } = VerticalAlignment.Stretch;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<AlignmentModifier>("alignment")
            .Catalog("对齐", "外观", static () => new FluentIcon { Icon = FluentGlyph.AlignLeft, FontSize = 16 })
            .Runtime<AlignmentRuntime>()
            .Inspector<AlignmentInspector>("对齐")
            .Gizmo<AlignmentGizmo>(GizmoActivation.Focused)
            .Field(HorizontalField,
                static model => model.Horizontal switch {
                    HorizontalAlignment.Stretch => "stretch",
                    HorizontalAlignment.Left => "left",
                    HorizontalAlignment.Center => "center",
                    HorizontalAlignment.Right => "right",
                    _ => throw new JsonException("Invalid horizontal alignment.")
                },
                static (model, value) => model.Horizontal = value switch {
                    "stretch" => HorizontalAlignment.Stretch,
                    "left" => HorizontalAlignment.Left,
                    "center" => HorizontalAlignment.Center,
                    "right" => HorizontalAlignment.Right,
                    _ => throw new JsonException("Invalid horizontal alignment.")
                })
            .Field(VerticalField,
                static model => model.Vertical switch {
                    VerticalAlignment.Stretch => "stretch",
                    VerticalAlignment.Top => "top",
                    VerticalAlignment.Center => "center",
                    VerticalAlignment.Bottom => "bottom",
                    _ => throw new JsonException("Invalid vertical alignment.")
                },
                static (model, value) => model.Vertical = value switch {
                    "stretch" => VerticalAlignment.Stretch,
                    "top" => VerticalAlignment.Top,
                    "center" => VerticalAlignment.Center,
                    "bottom" => VerticalAlignment.Bottom,
                    _ => throw new JsonException("Invalid vertical alignment.")
                });
    }
}

internal sealed class AlignmentRuntime : Decorator, IModifierRuntime<AlignmentModifier> {
    internal HorizontalAlignment Horizontal { get; private set; }
    internal VerticalAlignment Vertical { get; private set; }

    public Decorator Mount(AlignmentModifier model, ModifierContext context) => this;
    public void Update(AlignmentModifier model) => Align(model.Horizontal, model.Vertical);

    internal void Align(HorizontalAlignment horizontal, VerticalAlignment vertical) {
        if (Horizontal == horizontal && Vertical == vertical)
            return;
        Horizontal = horizontal;
        Vertical = vertical;
        InvalidateArrange();
    }

    // The wrapper fills its slot. Only the remaining, inner modifier chain is aligned.
    protected override Size ArrangeOverride(Size finalSize) {
        if (Child is not { } child)
            return finalSize;
        var width = Horizontal == HorizontalAlignment.Stretch ? finalSize.Width : Math.Min(child.DesiredSize.Width, finalSize.Width);
        var height = Vertical == VerticalAlignment.Stretch ? finalSize.Height : Math.Min(child.DesiredSize.Height, finalSize.Height);
        var x = Horizontal switch {
            HorizontalAlignment.Center => (finalSize.Width - width) / 2,
            HorizontalAlignment.Right => finalSize.Width - width,
            _ => 0
        };
        var y = Vertical switch {
            VerticalAlignment.Center => (finalSize.Height - height) / 2,
            VerticalAlignment.Bottom => finalSize.Height - height,
            _ => 0
        };
        child.Arrange(new Rect(x, y, width, height));
        return finalSize;
    }
}

internal sealed class AlignmentInspector : AppearanceInspector<AlignmentModifier> {
    static readonly HorizontalAlignment[] HorizontalValues = [
        HorizontalAlignment.Left, HorizontalAlignment.Center, HorizontalAlignment.Right, HorizontalAlignment.Stretch
    ];
    static readonly VerticalAlignment[] VerticalValues = [
        VerticalAlignment.Top, VerticalAlignment.Center, VerticalAlignment.Bottom, VerticalAlignment.Stretch
    ];
    static readonly SegmentedOption[] HorizontalOptions = [
        new("靠左", AlignmentIcons.HorizontalLeft),
        new("居中", AlignmentIcons.HorizontalCenter),
        new("靠右", AlignmentIcons.HorizontalRight),
        new("拉伸", AlignmentIcons.HorizontalStretch)
    ];
    static readonly SegmentedOption[] VerticalOptions = [
        new("靠上", AlignmentIcons.VerticalTop),
        new("居中", AlignmentIcons.VerticalCenter),
        new("靠下", AlignmentIcons.VerticalBottom),
        new("拉伸", AlignmentIcons.VerticalStretch)
    ];

    internal static readonly IReadOnlyList<string> HorizontalLabels = ["拉伸", "靠左", "居中", "靠右"];
    internal static readonly IReadOnlyList<string> VerticalLabels = ["拉伸", "靠上", "居中", "靠下"];

    readonly SegmentedChoice _horizontal = new(HorizontalOptions);
    readonly SegmentedChoice _vertical = new(VerticalOptions);

    public AlignmentInspector() {
        _horizontal.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < HorizontalValues.Length)
                target.Horizontal = HorizontalValues[index];
        };
        _vertical.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < VerticalValues.Length)
                target.Vertical = VerticalValues[index];
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = { Row("水平对齐", _horizontal), Row("竖直对齐", _vertical) }
        };
    }

    static Avalonia.Controls.Grid Row(string label, Control field) {
        var grid = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("56,*"),
            ColumnSpacing = 10
        };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Avalonia.Controls.Grid.SetColumn(field, 1);
        grid.Children.Add(field);
        return grid;
    }

    public override void Mount(AlignmentModifier target, InspectorContext context) {
        FieldHost.Identify(_horizontal, target, AlignmentModifier.HorizontalField.Id);
        FieldHost.Identify(_vertical, target, AlignmentModifier.VerticalField.Id);
        base.Mount(target, context);
    }

    protected override void ShowValues(AlignmentModifier target) {
        _horizontal.SelectedIndex = Array.IndexOf(HorizontalValues, target.Horizontal);
        _vertical.SelectedIndex = Array.IndexOf(VerticalValues, target.Vertical);
    }
}
