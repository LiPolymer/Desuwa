using Avalonia.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Controls;

internal static class AlignmentIcons {
    // Fluent names the center guide by its orientation, not the axis being moved.
    internal static Control HorizontalLeft() => Create(Icon.AlignLeft);
    internal static Control HorizontalCenter() => Create(Icon.AlignCenterVertical);
    internal static Control HorizontalRight() => Create(Icon.AlignRight);
    internal static Control HorizontalStretch() => Create(Icon.AlignStretchHorizontal);
    internal static Control VerticalTop() => Create(Icon.AlignTop);
    internal static Control VerticalCenter() => Create(Icon.AlignCenterHorizontal);
    internal static Control VerticalBottom() => Create(Icon.AlignBottom);
    internal static Control VerticalStretch() => Create(Icon.AlignStretchVertical);

    static FluentIcon Create(Icon icon) => new() {
        Icon = icon, FontSize = 16, Width = 16, Height = 16, IsHitTestVisible = false
    };
}
