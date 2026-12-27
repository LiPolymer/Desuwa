using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

internal static class PrefabMark {
    internal static Control Create() => new FluentIcon {
        Icon = Icon.Cube, FontSize = 13, Opacity = .5, IsHitTestVisible = false,
        Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
    };

    // Keep the mark beside a short name, reserving its width before trimming a long one.
    internal static Grid After(TextBlock caption) {
        var mark = Create();
        Grid.SetColumn(mark, 1);
        return new Grid {
            HorizontalAlignment = HorizontalAlignment.Left,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { caption, mark }
        };
    }
}
