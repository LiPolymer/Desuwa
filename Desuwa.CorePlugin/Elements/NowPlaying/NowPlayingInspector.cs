using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

internal static class NowPlayingInspector {
    static readonly NowPlayingLayout[] Layouts = [
        NowPlayingLayout.Card,
        NowPlayingLayout.Compact,
        NowPlayingLayout.Vinyl
    ];

    static readonly SegmentedOption[] LayoutOptions = [
        new("卡片布局", static () => new FluentIcon { Icon = Icon.CardUi, FontSize = 15 }),
        new("紧凑条", static () => new FluentIcon { Icon = Icon.DockRow, FontSize = 15, IsHitTestVisible = false }),
        new("黑胶唱片", static () => new FluentIcon { Icon = Icon.Record, FontSize = 15, IsHitTestVisible = false })
    ];

    internal static Control EditLayout(IPropertyBinding<NowPlayingLayout> binding, CancellationToken lifetime) {
        var layout = new SegmentedChoice(LayoutOptions) {
            SelectedIndex = binding.IsMixed ? -1 : Array.IndexOf(Layouts, binding.Value)
        };
        AutomationProperties.SetName(layout, "布局样式");
        layout.SelectionChanged += Select;
        binding.Changed += Refresh;
        lifetime.Register(() => {
            binding.Changed -= Refresh;
            layout.SelectionChanged -= Select;
        });
        return layout;

        void Select(int index) {
            if (index >= 0 && index < Layouts.Length)
                binding.Set(Layouts[index]);
        }
        void Refresh() => layout.SelectedIndex = binding.IsMixed ? -1 : Array.IndexOf(Layouts, binding.Value);
    }
}
