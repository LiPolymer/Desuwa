using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Typography;

public sealed partial class TypographyElement : Element, ITextElement {
    internal const double MinLetterSpacing = -20;
    internal const double MaxLetterSpacing = 120;
    internal const double MinLineHeight = 8;
    internal const double MaxLineHeight = 512;
    internal const double MinStrokeThickness = 0;
    internal const double MaxStrokeThickness = 32;

    static readonly string[] WeekdayNames = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];

    [ObservableProperty] public partial string Text { get; set; } = "DESUWA";
    [ObservableProperty] public partial ExpressionNode? TextExpression { get; set; }
    [ObservableProperty] public partial bool Vertical { get; set; } = false;
    [ObservableProperty] public partial double LetterSpacing { get; set; } = 2.0;
    [ObservableProperty] public partial double LineHeight { get; set; } = 0;
    [ObservableProperty] public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Center;
    [ObservableProperty] public partial bool WrapText { get; set; } = true;
    [ObservableProperty] public partial BrushSpec? Fill { get; set; }
    [ObservableProperty] public partial BrushSpec? Stroke { get; set; }
    [ObservableProperty] public partial double StrokeThickness { get; set; } = 0;
    [ObservableProperty] public partial bool Uppercase { get; set; } = false;

    public override PresentationActivity Activity =>
        ContainsDynamicTokens(Text) ? PresentationActivity.OnChange : PresentationActivity.Static;

    internal static TypographyElement CreateDefault() {
        var element = new TypographyElement();
        element.Modifiers.Add(new TypographyModifier {
            FontSize = 56,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidSpec(Colors.White)
        });
        return element;
    }

    internal static bool ContainsDynamicTokens(string? text) =>
        !string.IsNullOrEmpty(text) && TokenRegex().IsMatch(text);

    internal static string EvaluateText(string? rawText, DateTimeOffset utcNow, bool uppercase) {
        var text = rawText ?? string.Empty;
        if (text.Length == 0)
            return string.Empty;

        if (ContainsDynamicTokens(text)) {
            var local = TimeZoneInfo.ConvertTime(utcNow, TimeZoneInfo.Local);
            text = TokenRegex().Replace(text, match => {
                var key = match.Groups[1].Value.ToLowerInvariant();
                var arg = match.Groups[2].Success ? match.Groups[2].Value : null;
                return key switch {
                    "time" => FormatDateTime(local, arg ?? "HH:mm", match.Value),
                    "date" => FormatDateTime(local, arg ?? "yyyy.MM.dd", match.Value),
                    "weekday" => WeekdayNames[(int)local.DayOfWeek],
                    "greeting" => local.Hour switch {
                        >= 5 and < 12 => "早安",
                        >= 12 and < 18 => "午安",
                        _ => "晚安"
                    },
                    "year" => local.Year.ToString("D4", CultureInfo.InvariantCulture),
                    "month" => local.Month.ToString("D2", CultureInfo.InvariantCulture),
                    "day" => local.Day.ToString("D2", CultureInfo.InvariantCulture),
                    _ => match.Value
                };
            });
        }

        return uppercase ? text.ToUpper(CultureInfo.CurrentCulture) : text;
    }

    static string FormatDateTime(DateTimeOffset local, string format, string fallback) {
        if (string.IsNullOrWhiteSpace(format))
            return fallback;
        try {
            return local.ToString(format, CultureInfo.CurrentCulture);
        } catch (FormatException) {
            return fallback;
        }
    }

    [GeneratedRegex(@"\{(time|date|weekday|greeting|year|month|day)(?::([^}]+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();
}

internal static class TypographyState {
    internal static void Write(TypographyElement model, JsonObject data) {
        data["text"] = model.Text ?? string.Empty;
        if (model.TextExpression is { } expression)
            data["textExpression"] = ExpressionState.Write(expression);
        else
            data.Remove("textExpression");
        data["vertical"] = model.Vertical;
        data["letterSpacing"] = ValidateRange(model.LetterSpacing, "letterSpacing", TypographyElement.MinLetterSpacing, TypographyElement.MaxLetterSpacing);
        data["lineHeight"] = ValidateLineHeight(model.LineHeight);
        data["textAlignment"] = model.TextAlignment switch {
            TextAlignment.Left => "left",
            TextAlignment.Center => "center",
            TextAlignment.Right => "right",
            TextAlignment.Justify => "justify",
            _ => throw new JsonException("Invalid typography textAlignment.")
        };
        data["wrapText"] = model.WrapText;
        if (model.Fill is { } fill)
            data["fill"] = BrushState.Write(fill);
        else
            data.Remove("fill");

        if (model.Stroke is { } stroke)
            data["stroke"] = BrushState.Write(stroke);
        else
            data.Remove("stroke");

        data["strokeThickness"] = ValidateRange(model.StrokeThickness, "strokeThickness", TypographyElement.MinStrokeThickness, TypographyElement.MaxStrokeThickness);
        data["uppercase"] = model.Uppercase;
    }

    internal static void Read(TypographyElement model, JsonObject data) {
        var text = CorePlugin.Required<string>(data, "text");
        var vertical = CorePlugin.Required<bool>(data, "vertical");
        var letterSpacing = ValidateRange(CorePlugin.Required<double>(data, "letterSpacing"), "letterSpacing", TypographyElement.MinLetterSpacing, TypographyElement.MaxLetterSpacing);
        var lineHeight = ValidateLineHeight(CorePlugin.Required<double>(data, "lineHeight"));
        var alignment = CorePlugin.Required<string>(data, "textAlignment") switch {
            "left" => TextAlignment.Left,
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => throw new JsonException("Invalid typography textAlignment.")
        };
        var wrap = CorePlugin.Required<bool>(data, "wrapText");
        var fill = data.TryGetPropertyValue("fill", out var fillNode) ? BrushState.Read(fillNode) : null;
        var stroke = data.TryGetPropertyValue("stroke", out var strokeNode) ? BrushState.Read(strokeNode) : null;
        var strokeThickness = ValidateRange(CorePlugin.Required<double>(data, "strokeThickness"), "strokeThickness", TypographyElement.MinStrokeThickness, TypographyElement.MaxStrokeThickness);
        var uppercase = CorePlugin.Required<bool>(data, "uppercase");

        model.Text = text;
        if (data.Remove("textExpression", out var expression)) {
            var binding = ExpressionState.Read(expression ?? throw new JsonException("Expected a text expression."));
            model.TextExpression = binding.Type == ExpressionType.Text ? binding
                : throw new JsonException("Expected a text expression.");
        }
        model.Vertical = vertical;
        model.LetterSpacing = letterSpacing;
        model.LineHeight = lineHeight;
        model.TextAlignment = alignment;
        model.WrapText = wrap;
        model.Fill = fill;
        model.Stroke = stroke;
        model.StrokeThickness = strokeThickness;
        model.Uppercase = uppercase;
    }

    static double ValidateRange(double value, string field, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max
            ? value
            : throw new JsonException($"Expected '{field}' between {min} and {max}.");

    static double ValidateLineHeight(double value) =>
        double.IsFinite(value) && (value == 0 || value is >= TypographyElement.MinLineHeight and <= TypographyElement.MaxLineHeight)
            ? value
            : throw new JsonException($"Invalid typography lineHeight: {value}.");
}
