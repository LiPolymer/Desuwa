using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Typography;

internal static class TypographyInspectorHelpers {
    static readonly (string Label, string Token)[] Placeholders = [
        ("问候", "{greeting}"),
        ("日期", "{date:MM.dd}"),
        ("星期", "{weekday}"),
        ("时间", "{time:HH:mm}")
    ];

    internal static Control CreateTokenChips(TypographyElement target, InspectorContext context) {
        var panel = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        foreach (var (label, token) in Placeholders) {
            var chip = new Button {
                Content = $"+ {label}",
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 12
            };
            ToolTip.SetTip(chip, $"插入 {token}");
            chip.Click += (_, _) => target.Text = (target.Text ?? string.Empty) + token;
            panel.Children.Add(chip);
        }
        return panel;
    }
}
