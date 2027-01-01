using System;
using System.Globalization;
using Avalonia;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

internal sealed record PonderAction(PonderStep Step, string Caption) {
    internal double? Progress { get; set; }

    internal static string Describe(ModelField field, object? from, object? to, string? label, bool animate) {
        var hints = field.Hints.Number;
        string Number(double value) => (value * field.DisplayScale).ToString(hints?.Format ?? "0.##", CultureInfo.CurrentCulture) + hints?.Unit;
        string Format(object? value) {
            if (!field.Choices.IsDefaultOrEmpty) {
                var id = field.Type.EncodeBoxed(value)?.ToString();
                foreach (var choice in field.Choices) if (choice.Id == id) return choice.Label;
            }
            return value switch {
                bool b => b ? "开" : "关",
                null => "默认",
                double d => Number(d), float f => Number(f), int i => Number(i),
                Vector v => $"({Number(v.X)}, {Number(v.Y)})",
                Point p => $"({Number(p.X)}, {Number(p.Y)})",
                _ => value.ToString() ?? ""
            };
        }
        string title = label ?? field.Label;
        if (animate && from is Vector a && to is Vector b && (a.X == b.X) != (a.Y == b.Y)) {
            bool x = a.X != b.X;
            if (label == null) title += x ? " · X" : " · Y";
            return $"{title}　{Number(x ? a.X : a.Y)} → {Number(x ? b.X : b.Y)}";
        }
        return animate ? $"{title}　{Format(from)} → {Format(to)}" : $"{title}　{Format(to)}";
    }
}
