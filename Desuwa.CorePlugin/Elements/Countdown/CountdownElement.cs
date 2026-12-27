using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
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

public sealed partial class CountdownElement : Element, ITextElement {
    internal const double MinStrokeThickness = 2;
    internal const double MaxStrokeThickness = 32;

    internal static readonly ModelField<string> TitleField = new("title", "标题",
        Properties.Text.WithPlaceholder("例如：新年倒计时"), "新年倒计时", showInInspector: false);
    internal static readonly ModelField<CountdownMode> ModeField = new("mode", "模式",
        Properties.Enum(
            (CountdownMode.TargetDate, "目标日期"),
            (CountdownMode.DailyTime, "每日定时"),
            (CountdownMode.DayProgress, "今日进度"),
            (CountdownMode.WeekProgress, "本周进度"),
            (CountdownMode.MonthProgress, "本月进度"),
            (CountdownMode.YearProgress, "今年进度")),
        CountdownMode.YearProgress, showInInspector: false);
    internal static readonly ModelField<CountdownDisplayStyle> DisplayStyleField = new("displayStyle", "显示样式",
        Properties.Enum(
            (CountdownDisplayStyle.Digital, "数字"),
            (CountdownDisplayStyle.LinearBar, "进度条"),
            (CountdownDisplayStyle.Ring, "圆环")),
        CountdownDisplayStyle.Ring, showInInspector: false);
    internal static readonly ModelField<string> TargetDateIsoField = new("targetDateIso", "目标日期",
        Properties.Text.WithValidator(static iso => string.IsNullOrWhiteSpace(iso) || TryParseTargetDate(iso, out _)),
        string.Empty, showInInspector: false);
    internal static readonly ModelField<string> TargetTimeOfDayField = new("targetTimeOfDay", "目标时间",
        Properties.Text.WithPlaceholder("18:00").WithValidator(static tod => TryParseTimeOfDay(tod, out _)),
        "18:00", showInInspector: false);
    internal static readonly ModelField<bool> RepeatAnnuallyField = new("repeatAnnually", "每年重复", Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<bool> ShowSecondsField = new("showSeconds", "显示秒数", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowPercentField = new("showPercent", "显示百分比", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<Color> AccentColorField = new("accentColor", "强调色", Properties.Color, Color.Parse("#0078D4"), showInInspector: false);
    internal static readonly ModelField<double> StrokeThicknessField = new("strokeThickness", "线条粗细",
        Properties.Number.WithRange(MinStrokeThickness, MaxStrokeThickness).WithStep(0.5, largeStep: 2, dragStep: 0.5).WithUnit("DIP").WithFormat("0.##"),
        8, showInInspector: false);
    internal static readonly ModelField<string> TimeZoneIdField = new("timeZoneId", "时区", CoreProperties.TimeZone, TimeZoneInfo.Local.Id, showInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ObservableProperty] public partial string Title { get; set; } = "新年倒计时";
    [ObservableProperty] public partial CountdownMode Mode { get; set; } = CountdownMode.YearProgress;
    [ObservableProperty] public partial CountdownDisplayStyle DisplayStyle { get; set; } = CountdownDisplayStyle.Ring;
    [ObservableProperty] public partial string TargetDateIso { get; set; } = string.Empty;
    [ObservableProperty] public partial string TargetTimeOfDay { get; set; } = "18:00";
    [ObservableProperty] public partial bool RepeatAnnually { get; set; }
    [ObservableProperty] public partial bool ShowSeconds { get; set; } = true;
    [ObservableProperty] public partial bool ShowPercent { get; set; } = true;
    [ObservableProperty] public partial Color AccentColor { get; set; } = Color.Parse("#0078D4");
    [ObservableProperty] public partial double StrokeThickness { get; set; } = 8;
    [ObservableProperty] public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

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
