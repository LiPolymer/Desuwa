using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.AudioVisualizer;

internal static class AudioVisualizerInspectorHelpers {
    static readonly VisualizerStyle[] StyleValues = [
        VisualizerStyle.Bars,
        VisualizerStyle.MirrorWave,
        VisualizerStyle.Ring,
        VisualizerStyle.Dots
    ];

    static readonly SegmentedOption[] StyleOptions = [
        new("柱状频谱", static () => StyleIcon(Icon.DataBarVertical)),
        new("对称波形", static () => StyleIcon(Icon.DataArea)),
        new("环形频谱", static () => StyleIcon(Icon.CircleMultipleConcentric)),
        new("点阵矩阵", static () => StyleIcon(Icon.GridDots))
    ];

    internal static Control EditStyle(AudioVisualizerElement target, InspectorContext context) {
        var style = new SegmentedChoice(StyleOptions) {
            SelectedIndex = Array.IndexOf(StyleValues, target.Style)
        };
        AutomationProperties.SetName(style, "显示样式");

        void Select(int index) {
            if (index >= 0 && index < StyleValues.Length)
                target.Style = StyleValues[index];
        }

        void Refresh(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(AudioVisualizerElement.Style))
                style.SelectedIndex = Array.IndexOf(StyleValues, target.Style);
        }

        style.SelectionChanged += Select;
        target.PropertyChanged += Refresh;
        context.Lifetime.Register(() => {
            target.PropertyChanged -= Refresh;
            style.SelectionChanged -= Select;
        });

        return new StackPanel {
            Spacing = 4,
            Children = {
                new TextBlock { Text = "显示样式", FontSize = 12 },
                style
            }
        };
    }

    static FluentIcon StyleIcon(Icon symbol) => new() {
        Icon = symbol,
        FontSize = 16,
        Width = 16,
        Height = 16,
        IsHitTestVisible = false
    };
}
