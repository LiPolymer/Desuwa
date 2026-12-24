using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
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

    internal static Control EditLayout(NowPlayingElement target, InspectorContext context) {
        var layout = new SegmentedChoice(LayoutOptions) { SelectedIndex = Array.IndexOf(Layouts, target.Layout) };
        AutomationProperties.SetName(layout, "布局样式");
        layout.SelectionChanged += Select;
        target.PropertyChanged += Refresh;
        context.Lifetime.Register(() => {
            target.PropertyChanged -= Refresh;
            layout.SelectionChanged -= Select;
        });
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "布局样式" }, layout } };

        void Select(int index) => target.Layout = Layouts[index];
        void Refresh(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(NowPlayingElement.Layout))
                layout.SelectedIndex = Array.IndexOf(Layouts, target.Layout);
        }
    }
}
