using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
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

    internal static readonly TemplateDialect ClockDialect = new(
        [
            new("问候", "{greeting}", () => EvaluateText("{greeting}", DateTimeOffset.UtcNow)),
            new("日期", "{date:MM.dd}", () => EvaluateText("{date:MM.dd}", DateTimeOffset.UtcNow)),
            new("星期", "{weekday}", () => EvaluateText("{weekday}", DateTimeOffset.UtcNow)),
            new("时间", "{time:HH:mm}", () => EvaluateText("{time:HH:mm}", DateTimeOffset.UtcNow)),
            new("年", "{year}", () => EvaluateText("{year}", DateTimeOffset.UtcNow)),
            new("月", "{month}", () => EvaluateText("{month}", DateTimeOffset.UtcNow)),
            new("日", "{day}", () => EvaluateText("{day}", DateTimeOffset.UtcNow))
        ],
        ParseDynamicTokens,
        Category: "日期与时间");

    internal static readonly ModelField<string> TextField = new("text", "文本内容",
        Properties.TemplateText(ClockDialect)
            .WithMultiline().WithPlaceholder("输入 { 插入变量、日期或时间…"),
        "DESUWA", drivable: true, showInInspector: false);
    internal static readonly ModelField<TextAlignment> TextAlignmentField = new("textAlignment", "对齐方式",
        CoreProperties.TextAlignment,
        TextAlignment.Center, showInInspector: false);
    internal static readonly ModelField<double> LetterSpacingField = new("letterSpacing", "字距",
        Properties.Number.WithRange(MinLetterSpacing, MaxLetterSpacing).WithStep(0.5, largeStep: 2, dragStep: 0.5).WithUnit("DIP").WithFormat("0.##"),
        2.0, showInInspector: false);
    internal static readonly ModelField<double> LineHeightField = new("lineHeight", "行距（0=自动）",
        Properties.Number.WithRange(0, MaxLineHeight).WithStep(1, largeStep: 8, dragStep: 1).WithUnit("DIP").WithFormat("0.##")
            .WithValidator(static v => double.IsFinite(v) && (v == 0 || v is >= MinLineHeight and <= MaxLineHeight))
            .WithCoerce(static v => !double.IsFinite(v) || v < MinLineHeight ? 0 : Math.Clamp(v, MinLineHeight, MaxLineHeight)),
        0, showInInspector: false);
    internal static readonly ModelField<bool> VerticalField = new("vertical", "竖排", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<bool> UppercaseField = new("uppercase", "全大写", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<bool> WrapTextField = new("wrapText", "自动换行", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<double> StrokeThicknessField = new("strokeThickness", "描边宽度",
        Properties.Number.WithRange(MinStrokeThickness, MaxStrokeThickness).WithStep(0.1, largeStep: 1, dragStep: 0.2).WithUnit("DIP").WithFormat("0.##"),
        0, showInInspector: false);

    [ObservableProperty] public partial string Text { get; set; } = "DESUWA";
    [ObservableProperty] public partial bool Vertical { get; set; } = false;
    [ObservableProperty] public partial double LetterSpacing { get; set; } = 2.0;
    [ObservableProperty] public partial double LineHeight { get; set; } = 0;
    [ObservableProperty] public partial TextAlignment TextAlignment { get; set; } = TextAlignment.Center;
    [ObservableProperty] public partial bool WrapText { get; set; } = true;
    public TypographyElement() {
        FillModel = new(this, () => OnPropertyChanged(nameof(Fill)));
        StrokeModel = new(this, () => OnPropertyChanged(nameof(Stroke)));
    }

    public BrushModel FillModel { get; }
    public BrushModel StrokeModel { get; }
    public BrushSpec? Fill { get => FillModel.Value; set => FillModel.Value = value; }
    public BrushSpec? Stroke { get => StrokeModel.Value; set => StrokeModel.Value = value; }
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

    internal static IEnumerable<TemplateToken> ParseDynamicTokens(string source) {
        if (string.IsNullOrEmpty(source)) yield break;
        foreach (Match match in TokenRegex().Matches(source)) {
            var key = match.Groups[1].Value.ToLowerInvariant();
            var argGroup = match.Groups[2];
            var arg = argGroup.Success ? argGroup.Value : null;
            int editStart = -1, editLen = 0;
            if (key is "time" or "date") {
                if (argGroup.Success) {
                    editStart = argGroup.Index;
                    editLen = argGroup.Length;
                } else {
                    editStart = match.Index + match.Length - 1;
                    editLen = 0;
                }
            }
            var (label, detail) = key switch {
                "time" => ("时间", string.IsNullOrWhiteSpace(arg) ? "HH:mm" : arg),
                "date" => ("日期", string.IsNullOrWhiteSpace(arg) ? "yyyy.MM.dd" : arg),
                "weekday" => ("星期", (string?)null),
                "greeting" => ("问候", (string?)null),
                "year" => ("年", (string?)null),
                "month" => ("月", (string?)null),
                "day" => ("日", (string?)null),
                _ => ((string?)null, (string?)null)
            };
            if (label != null) {
                yield return new TemplateToken(
                    match.Index, match.Length, label, detail,
                    Tone: TemplateTokenTone.Neutral,
                    EditableStart: editStart,
                    EditableLength: editLen);
            }
        }
    }

    internal static string EvaluateText(string? rawText, DateTimeOffset utcNow) {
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

        return text;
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
