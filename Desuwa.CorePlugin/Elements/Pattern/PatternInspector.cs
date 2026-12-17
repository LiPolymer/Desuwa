using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Pattern;

internal sealed partial class PatternInspector : ValueInspector<PatternElement> {
    static readonly PatternKind[] Kinds = [PatternKind.Dots, PatternKind.Crosses, PatternKind.Grid, PatternKind.Rules];
    readonly FANumberBox _pitch, _weight;
    readonly Slider _pitchSlider, _weightSlider;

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

        (_pitch, _pitchSlider, var pitchRow) = Range("间距（DIP）", PatternElement.MinPitch, PatternElement.MaxPitch,
            static (target, value) => target.Pitch = value);
        (_weight, _weightSlider, var weightRow) = Range("粗细（间距的 %）", PatternElement.MinWeight, PatternElement.MaxWeight,
            static (target, value) => target.WeightPercent = value);
        PitchHost.Child = pitchRow;
        WeightHost.Child = weightRow;
    }

    (FANumberBox, Slider, SliderNumberRow) Range(string label, int min, int max, Action<PatternElement, double> apply) {
        var slider = new Slider {
            Minimum = min, Maximum = max, IsSnapToTickEnabled = true, TickFrequency = 1
        };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                apply(target, e.NewValue);
        };
        var box = ValueField(label, min, max, apply);
        return (box, slider, new SliderNumberRow(box, slider));
    }

    protected override void ShowValues(PatternElement target) {
        KindField.SelectedIndex = Array.IndexOf(Kinds, target.Kind);
        ColorField.Color = target.Color;
        _pitch.Value = _pitchSlider.Value = target.Pitch;
        _weight.Value = _weightSlider.Value = target.WeightPercent;
    }
}
