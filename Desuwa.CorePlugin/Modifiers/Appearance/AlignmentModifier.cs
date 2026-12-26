using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class AlignmentModifier : Modifier {
    static readonly PropertyType<HorizontalAlignment> HorizontalType = Properties.Enum<HorizontalAlignment>(
        (HorizontalAlignment.Stretch, "拉伸"),
        (HorizontalAlignment.Left, "靠左"),
        (HorizontalAlignment.Center, "居中"),
        (HorizontalAlignment.Right, "靠右"));

    static readonly PropertyType<VerticalAlignment> VerticalType = Properties.Enum<VerticalAlignment>(
        (VerticalAlignment.Stretch, "拉伸"),
        (VerticalAlignment.Top, "靠上"),
        (VerticalAlignment.Center, "居中"),
        (VerticalAlignment.Bottom, "靠下"));

    internal static readonly ModelField<HorizontalAlignment> HorizontalField = new("horizontal", "水平对齐",
        HorizontalType, HorizontalAlignment.Stretch, showInInspector: false);
    internal static readonly ModelField<VerticalAlignment> VerticalField = new("vertical", "竖直对齐",
        VerticalType, VerticalAlignment.Stretch, showInInspector: false);

    internal static readonly IReadOnlyList<string> HorizontalLabels = ["拉伸", "靠左", "居中", "靠右"];
    internal static readonly IReadOnlyList<string> VerticalLabels = ["拉伸", "靠上", "居中", "靠下"];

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

    [ObservableProperty] public partial HorizontalAlignment Horizontal { get; set; } = HorizontalAlignment.Stretch;
    [ObservableProperty] public partial VerticalAlignment Vertical { get; set; } = VerticalAlignment.Stretch;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<AlignmentModifier>("alignment")
            .Catalog("对齐", "外观", static () => new FluentIcon { Icon = FluentGlyph.AlignLeft, FontSize = 16 })
            .Runtime<AlignmentRuntime>()
            .Gizmo<AlignmentGizmo>(GizmoActivation.Focused)
            .Inspector("对齐", static ui => ui.CustomMulti(BuildChoices))
            .Field(HorizontalField, static model => model.Horizontal, static (model, value) => model.Horizontal = value)
            .Field(VerticalField, static model => model.Vertical, static (model, value) => model.Vertical = value);
    }

    static Control BuildChoices(IReadOnlyList<AlignmentModifier> targets, InspectorContext context) {
        var horizontal = new SegmentedChoice(HorizontalOptions);
        var vertical = new SegmentedChoice(VerticalOptions);
        if (targets.Count == 1) {
            FieldHost.Identify(horizontal, targets[0], HorizontalField.Id);
            FieldHost.Identify(vertical, targets[0], VerticalField.Id);
        }

        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                var h = targets[0].Horizontal;
                bool hMixed = false;
                var v = targets[0].Vertical;
                bool vMixed = false;
                for (int i = 1; i < targets.Count; i++) {
                    if (targets[i].Horizontal != h) hMixed = true;
                    if (targets[i].Vertical != v) vMixed = true;
                }
                horizontal.SelectedIndex = hMixed ? -1 : Array.IndexOf(HorizontalValues, h);
                vertical.SelectedIndex = vMixed ? -1 : Array.IndexOf(VerticalValues, v);
            } finally {
                syncing = false;
            }
        }

        horizontal.SelectionChanged += index => {
            if (syncing || index < 0 || index >= HorizontalValues.Length) return;
            var value = HorizontalValues[index];
            foreach (var target in targets) target.Horizontal = value;
        };
        vertical.SelectionChanged += index => {
            if (syncing || index < 0 || index >= VerticalValues.Length) return;
            var value = VerticalValues[index];
            foreach (var target in targets) target.Vertical = value;
        };

        void OnChanged(object? _, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(Horizontal) or nameof(Vertical) or null or "")
                Sync();
        }
        foreach (var target in targets) target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => {
            foreach (var target in targets) target.PropertyChanged -= OnChanged;
        });
        Sync();

        return new StackPanel {
            Spacing = 8,
            Children = { Row("水平对齐", horizontal), Row("竖直对齐", vertical) }
        };
    }

    static Grid Row(string label, Control field) {
        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("88,*"),
            ColumnSpacing = 8
        };
        grid.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(field, 1);
        grid.Children.Add(field);
        return grid;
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
