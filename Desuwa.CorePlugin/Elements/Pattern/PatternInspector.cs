using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Pattern;

internal sealed partial class PatternInspector : ValueInspector<PatternElement> {
    static readonly PatternKind[] Kinds = [PatternKind.Dots, PatternKind.Crosses, PatternKind.Grid, PatternKind.Rules];
    readonly ScrubNumber _pitch, _weight;

    public PatternInspector() {
        InitializeComponent();
        KindField.ItemsSource = new[] { "圆点", "十字", "方格", "横线" };
        KindField.SelectionChanged += (_, _) => {
            if (Editing is { } target && KindField.SelectedIndex >= 0)
                target.Kind = Kinds[KindField.SelectedIndex];
        };
        ColorField.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };

        _pitch = ScrubField("间距（DIP）", PatternElement.MinPitch, PatternElement.MaxPitch,
            static (target, value) => target.Pitch = value);
        _weight = ScrubField("粗细（间距的 %）", PatternElement.MinWeight, PatternElement.MaxWeight,
            static (target, value) => target.WeightPercent = value);
        PitchHost.Child = _pitch;
        WeightHost.Child = _weight;
    }

    protected override void ShowValues(PatternElement target) {
        KindField.SelectedIndex = Array.IndexOf(Kinds, target.Kind);
        ColorField.Color = target.Color;
        _pitch.Value = target.Pitch;
        _weight.Value = target.WeightPercent;
    }
}
