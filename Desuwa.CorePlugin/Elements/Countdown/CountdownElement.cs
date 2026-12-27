using System.Globalization;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Countdown;

public enum CountdownMode {
    TargetDate,
    DailyTime,
    DayProgress,
    WeekProgress,
    MonthProgress,
    YearProgress
}

public enum CountdownDisplayStyle {
    Digital,
    LinearBar,
    Ring
}

internal readonly record struct CountdownSnapshot(
    string PrimaryText,
    string SecondaryText,
    double Progress);

[Element("countdown", "倒计时", "时间")]
public sealed partial class CountdownElement : Element, ITextElement {
    internal const double MinStrokeThickness = 2;
    internal const double MaxStrokeThickness = 32;

    static readonly PropertyType<CountdownMode> ModeType = Properties.Enum(
        (CountdownMode.TargetDate, "目标日期"),
        (CountdownMode.DailyTime, "每日定时"),
        (CountdownMode.DayProgress, "今日进度"),
        (CountdownMode.WeekProgress, "本周进度"),
        (CountdownMode.MonthProgress, "本月进度"),
        (CountdownMode.YearProgress, "今年进度"));
    static readonly PropertyType<CountdownDisplayStyle> DisplayStyleType = Properties.Enum(
        (CountdownDisplayStyle.Digital, "数字"),
        (CountdownDisplayStyle.LinearBar, "进度条"),
        (CountdownDisplayStyle.Ring, "圆环"));
    static readonly PropertyType<string> TargetDateIsoType = Properties.Text
        .WithValidator(static iso => string.IsNullOrWhiteSpace(iso) || TryParseTargetDate(iso, out _));
    static readonly PropertyType<string> TargetTimeOfDayType = Properties.Text
        .WithPlaceholder("18:00")
        .WithValidator(static tod => TryParseTimeOfDay(tod, out _));

    bool IsTargetDate => Mode == CountdownMode.TargetDate;
    bool SupportsShowSeconds => Mode is CountdownMode.TargetDate or CountdownMode.DailyTime || !ShowPercent;
    bool HasVisualStyle => DisplayStyle != CountdownDisplayStyle.Digital;

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ModelProperty("title", "标题", Placeholder = "例如：新年倒计时", ShowInInspector = false)]
    public partial string Title { get; set; } = "新年倒计时";
    [ModelProperty("mode", "模式", Type = nameof(ModeType), ShowInInspector = false)]
    public partial CountdownMode Mode { get; set; } = CountdownMode.YearProgress;
    [ModelProperty("displayStyle", "显示样式", Type = nameof(DisplayStyleType), ShowInInspector = false)]
    public partial CountdownDisplayStyle DisplayStyle { get; set; } = CountdownDisplayStyle.Ring;
    [ModelProperty("targetDateIso", "目标日期", Type = nameof(TargetDateIsoType), ShowInInspector = false)]
    public partial string TargetDateIso { get; set; } = string.Empty;
    [ModelProperty("targetTimeOfDay", "目标时间", Type = nameof(TargetTimeOfDayType), ShowInInspector = false)]
    public partial string TargetTimeOfDay { get; set; } = "18:00";
    [ModelProperty("repeatAnnually", "每年重复", ShowInInspector = false, Visible = nameof(IsTargetDate))]
    public partial bool RepeatAnnually { get; set; }
    [ModelProperty("showSeconds", "显示秒数", ShowInInspector = false, Visible = nameof(SupportsShowSeconds))]
    public partial bool ShowSeconds { get; set; } = true;
    [ModelProperty("showPercent", "显示百分比", ShowInInspector = false)]
    public partial bool ShowPercent { get; set; } = true;
    [ModelProperty("strokeThickness", "线条粗细", PropertyKind.Number, Min = MinStrokeThickness, Max = MaxStrokeThickness, Step = 0.5, LargeStep = 2, DragStep = 0.5, Unit = "DIP", Format = "0.##",
        ShowInInspector = false, Visible = nameof(HasVisualStyle))]
    public partial double StrokeThickness { get; set; } = 8;
    [ModelProperty("accentColor", "强调色", ShowInInspector = false, Visible = nameof(HasVisualStyle))]
    public partial Color AccentColor { get; set; } = Color.Parse("#0078D4");
    [ModelProperty("timeZoneId", "时区", Type = "CoreProperties.TimeZone", ShowInInspector = false)]
    public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

    internal static CountdownElement CreateDefault() {
        var countdown = new CountdownElement {
            Mode = CountdownMode.YearProgress,
            Title = "今年已过",
            DisplayStyle = CountdownDisplayStyle.LinearBar
        };
        return CardDefaults.Apply(countdown, 16, 14);
    }

    internal static bool TryParseTargetDate(string? iso, out DateTime result) {
        if (string.IsNullOrWhiteSpace(iso)) {
            result = default;
            return false;
        }
        return DateTime.TryParse(iso.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    internal static bool TryParseTimeOfDay(string? text, out TimeOnly result) {
        if (string.IsNullOrWhiteSpace(text)) {
            result = default;
            return false;
        }
        return TimeOnly.TryParseExact(text.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    internal CountdownSnapshot ComputeSnapshot(DateTimeOffset utcNow, TimeZoneInfo zone) {
        var localNow = TimeZoneInfo.ConvertTime(utcNow, zone).DateTime;

        return Mode switch {
            CountdownMode.TargetDate => ComputeTargetDate(localNow),
            CountdownMode.DailyTime => ComputeDailyTime(localNow),
            CountdownMode.DayProgress => ComputePeriodProgress(
                localNow,
                localNow.Date,
                localNow.Date.AddDays(1),
                "今日剩余"),
            CountdownMode.WeekProgress => ComputeWeekProgress(localNow),
            CountdownMode.MonthProgress => ComputePeriodProgress(
                localNow,
                new DateTime(localNow.Year, localNow.Month, 1),
                new DateTime(localNow.Year, localNow.Month, 1).AddMonths(1),
                "本月剩余"),
            CountdownMode.YearProgress => ComputePeriodProgress(
                localNow,
                new DateTime(localNow.Year, 1, 1),
                new DateTime(localNow.Year + 1, 1, 1),
                "今年剩余"),
            _ => new CountdownSnapshot("—", string.Empty, 0)
        };
    }

    CountdownSnapshot ComputeTargetDate(DateTime localNow) {
        DateTime target;
        if (TryParseTargetDate(TargetDateIso, out var parsed)) {
            target = parsed;
        } else {
            // Sensible fallback: next New Year's Day
            target = new DateTime(localNow.Year + 1, 1, 1);
        }

        if (RepeatAnnually && target <= localNow) {
            int nextYear = localNow.Year;
            target = WithYearClamped(target, nextYear);
            if (target <= localNow)
                target = WithYearClamped(target, nextYear + 1);
        }

        var remaining = target - localNow;
        if (remaining <= TimeSpan.Zero) {
            return new CountdownSnapshot(
                ShowPercent ? "100%" : "已到达",
                "已到达",
                1.0);
        }

        double progress;
        if (RepeatAnnually) {
            var prev = WithYearClamped(target, target.Year - 1);
            var total = (target - prev).TotalSeconds;
            progress = total > 0 ? Math.Clamp(1.0 - remaining.TotalSeconds / total, 0, 1) : 0;
        } else {
            progress = Math.Clamp(1.0 - remaining.TotalDays / 365.0, 0.02, 0.99);
        }

        string formatted = FormatRemaining(remaining, ShowSeconds);
        string secondary = ShowPercent ? $"{progress * 100:0.0}%" : target.ToString("yyyy-MM-dd");
        return new CountdownSnapshot(formatted, secondary, progress);
    }

    CountdownSnapshot ComputeDailyTime(DateTime localNow) {
        var tod = TryParseTimeOfDay(TargetTimeOfDay, out var parsed)
            ? parsed
            : new TimeOnly(18, 0);

        var target = localNow.Date + tod.ToTimeSpan();
        if (target <= localNow)
            target = target.AddDays(1);

        var remaining = target - localNow;
        double progress = Math.Clamp(1.0 - remaining.TotalSeconds / 86400.0, 0, 1);
        string formatted = FormatRemaining(remaining, ShowSeconds);
        string secondary = ShowPercent ? $"{progress * 100:0.0}%" : tod.ToString("HH:mm");
        return new CountdownSnapshot(formatted, secondary, progress);
    }

    CountdownSnapshot ComputeWeekProgress(DateTime localNow) {
        int daysSinceMonday = ((int)localNow.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        var start = localNow.Date.AddDays(-daysSinceMonday);
        var end = start.AddDays(7);
        return ComputePeriodProgress(localNow, start, end, "本周剩余");
    }

    CountdownSnapshot ComputePeriodProgress(DateTime localNow, DateTime start, DateTime end, string remainingLabel) {
        double total = (end - start).TotalSeconds;
        double elapsed = (localNow - start).TotalSeconds;
        double progress = total > 0 ? Math.Clamp(elapsed / total, 0, 1) : 0;
        var remaining = end - localNow;
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;

        string percentText = $"{progress * 100:0.0}%";
        string remText = FormatRemaining(remaining, ShowSeconds);

        return ShowPercent
            ? new CountdownSnapshot(percentText, $"{remainingLabel} {remText}", progress)
            : new CountdownSnapshot(remText, percentText, progress);
    }

    static DateTime WithYearClamped(DateTime dt, int year) {
        int day = Math.Min(dt.Day, DateTime.DaysInMonth(year, dt.Month));
        return new DateTime(year, dt.Month, day, dt.Hour, dt.Minute, dt.Second);
    }

    static string FormatRemaining(TimeSpan remaining, bool showSeconds) {
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;

        int totalDays = (int)remaining.TotalDays;
        if (totalDays > 0) {
            return showSeconds
                ? $"{totalDays}天 {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
                : $"{totalDays}天 {remaining.Hours:00}:{remaining.Minutes:00}";
        }

        return showSeconds
            ? $"{remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"{remaining.Hours:00}:{remaining.Minutes:00}";
    }
}
