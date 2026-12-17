using Avalonia;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Controls;

internal sealed partial class SliderNumberRow : UserControl {
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<SliderNumberRow, string?>(nameof(Label));
    public static readonly StyledProperty<FANumberBox?> NumberProperty =
        AvaloniaProperty.Register<SliderNumberRow, FANumberBox?>(nameof(Number));
    public static readonly StyledProperty<Slider?> SliderProperty =
        AvaloniaProperty.Register<SliderNumberRow, Slider?>(nameof(Slider));

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public FANumberBox? Number { get => GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
    public Slider? Slider { get => GetValue(SliderProperty); set => SetValue(SliderProperty, value); }

    public SliderNumberRow() => InitializeComponent();

    internal SliderNumberRow(FANumberBox number, Slider slider) : this() {
        SetNumber(number);
        Slider = slider;
    }

    internal void SetNumber(FANumberBox number) {
        Label = (string?)number.Header;
        number.Header = null;
        Number = number;
    }
}
