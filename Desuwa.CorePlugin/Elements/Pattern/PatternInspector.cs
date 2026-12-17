using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Pattern;

internal sealed class PatternInspector : ValueInspector<PatternElement> {
    static readonly PatternKind[] Kinds = [PatternKind.Dots, PatternKind.Crosses, PatternKind.Grid, PatternKind.Rules];
    readonly ComboBox _kind = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "圆点", "十字", "方格", "横线" }
    };
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly FANumberBox _pitch, _weight;
    readonly Slider _pitchSlider, _weightSlider;

    public PatternInspector() {
        AutomationProperties.SetName(_kind, "图案类型");
        AutomationProperties.SetName(_color, "图案颜色");
        _kind.SelectionChanged += (_, _) => {
            if (Editing is { } target && _kind.SelectedIndex >= 0)
                target.Kind = Kinds[_kind.SelectedIndex];
        };
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };

        (_pitch, _pitchSlider, var pitchRow) = Range("间距（DIP）", PatternElement.MinPitch, PatternElement.MaxPitch,
            static (target, value) => target.Pitch = value);
        (_weight, _weightSlider, var weightRow) = Range("粗细（间距的 %）", PatternElement.MinWeight, PatternElement.MaxWeight,
            static (target, value) => target.WeightPercent = value);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new TextBlock { Text = "图案类型" }, _kind,
                new TextBlock { Text = "颜色" }, _color,
                pitchRow, weightRow,
                new TextBlock {
                    FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap,
                    Text = "水平拖动画布内的圆点调间距，按 Shift 每 4 DIP 吸附。搭配「渐隐蒙版」可让纹理在边缘消失。"
                }
            }
        };
    }

    (FANumberBox, Slider, Grid) Range(string label, int min, int max, Action<PatternElement, double> apply) {
        var slider = new Slider {
            Minimum = min, Maximum = max, IsSnapToTickEnabled = true, TickFrequency = 1,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                apply(target, e.NewValue);
        };
        var box = ValueField(label, min, max, apply);
        Grid.SetColumn(slider, 1);
        var row = new Grid {
            ColumnDefinitions = new ColumnDefinitions("112,*"), ColumnSpacing = 8,
            Children = { box, slider }
        };
        return (box, slider, row);
    }

    protected override void ShowValues(PatternElement target) {
        _kind.SelectedIndex = Array.IndexOf(Kinds, target.Kind);
        _color.Color = target.Color;
        _pitch.Value = _pitchSlider.Value = target.Pitch;
        _weight.Value = _weightSlider.Value = target.WeightPercent;
    }
}
