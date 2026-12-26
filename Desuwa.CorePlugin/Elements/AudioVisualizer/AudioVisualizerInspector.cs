using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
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

    internal static Control EditStyle(IPropertyBinding<VisualizerStyle> binding, CancellationToken lifetime) {
        var style = new SegmentedChoice(StyleOptions) {
            SelectedIndex = binding.IsMixed ? -1 : Array.IndexOf(StyleValues, binding.Value)
        };
        AutomationProperties.SetName(style, "显示样式");

        void Select(int index) {
            if (index >= 0 && index < StyleValues.Length)
                binding.Set(StyleValues[index]);
        }

        void Refresh() => style.SelectedIndex = binding.IsMixed ? -1 : Array.IndexOf(StyleValues, binding.Value);

        style.SelectionChanged += Select;
        binding.Changed += Refresh;
        lifetime.Register(() => {
            binding.Changed -= Refresh;
            style.SelectionChanged -= Select;
        });

        return style;
    }

    static FluentIcon StyleIcon(Icon symbol) => new() {
        Icon = symbol,
        FontSize = 16,
        Width = 16,
        Height = 16,
        IsHitTestVisible = false
    };
}
