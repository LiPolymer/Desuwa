using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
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
            chip.Click += (_, _) => {
                var box = FindTextEditor(panel, target);
                var current = target.Text ?? string.Empty;
                if (box != null) {
                    int start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, current.Length);
                    int end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, current.Length);
                    var next = string.Concat(current.AsSpan(0, start), token, current.AsSpan(end));
                    target.Text = next;
                    if (box.Text != next)
                        box.Text = next;
                    int caret = start + token.Length;
                    box.SelectionStart = caret;
                    box.SelectionEnd = caret;
                    box.CaretIndex = caret;
                    box.Focus();
                } else {
                    target.Text = current + token;
                }
            };
            panel.Children.Add(chip);
        }
        return panel;
    }

    static TextBox? FindTextEditor(Control anchor, TypographyElement target) {
        if (anchor.Parent is not Panel parent)
            return null;
        foreach (var child in parent.Children) {
            var id = FieldHost.TargetOf(child);
            if (id != null && ReferenceEquals(id.Model, target) && id.FieldId == TypographyElement.TextField.Id)
                return child.FindDescendantOfType<TextBox>();
        }
        return null;
    }
}
