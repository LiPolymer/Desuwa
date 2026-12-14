using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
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

internal static class CountdownState {
    internal static void Write(CountdownElement countdown, JsonObject data) {
        ValidateTimeZone(countdown.TimeZoneId);
        ValidateTargetDate(countdown.TargetDateIso);
        ValidateTimeOfDay(countdown.TargetTimeOfDay);
        ValidateStrokeThickness(countdown.StrokeThickness);

        data["title"] = countdown.Title ?? string.Empty;
        data["mode"] = countdown.Mode switch {
            CountdownMode.TargetDate => "targetDate",
            CountdownMode.DailyTime => "dailyTime",
            CountdownMode.DayProgress => "dayProgress",
            CountdownMode.WeekProgress => "weekProgress",
            CountdownMode.MonthProgress => "monthProgress",
            CountdownMode.YearProgress => "yearProgress",
            _ => throw new JsonException("Invalid countdown mode.")
        };
        data["displayStyle"] = countdown.DisplayStyle switch {
            CountdownDisplayStyle.Digital => "digital",
            CountdownDisplayStyle.LinearBar => "linearBar",
            CountdownDisplayStyle.Ring => "ring",
            _ => throw new JsonException("Invalid countdown displayStyle.")
        };
        data["targetDateIso"] = countdown.TargetDateIso ?? string.Empty;
        data["targetTimeOfDay"] = countdown.TargetTimeOfDay ?? "18:00";
        data["repeatAnnually"] = countdown.RepeatAnnually;
        data["showSeconds"] = countdown.ShowSeconds;
        data["showPercent"] = countdown.ShowPercent;
        data["accentColor"] = $"#{countdown.AccentColor.ToUInt32():X8}";
        data["strokeThickness"] = countdown.StrokeThickness;
        data["timeZoneId"] = countdown.TimeZoneId;
    }

    internal static void Read(CountdownElement countdown, JsonObject data) {
        var title = CorePlugin.Required<string>(data, "title");
        var mode = CorePlugin.Required<string>(data, "mode") switch {
            "targetDate" => CountdownMode.TargetDate,
            "dailyTime" => CountdownMode.DailyTime,
            "dayProgress" => CountdownMode.DayProgress,
            "weekProgress" => CountdownMode.WeekProgress,
            "monthProgress" => CountdownMode.MonthProgress,
            "yearProgress" => CountdownMode.YearProgress,
            _ => throw new JsonException("Invalid countdown mode.")
        };
        var displayStyle = CorePlugin.Required<string>(data, "displayStyle") switch {
            "digital" => CountdownDisplayStyle.Digital,
            "linearBar" => CountdownDisplayStyle.LinearBar,
            "ring" => CountdownDisplayStyle.Ring,
            _ => throw new JsonException("Invalid countdown displayStyle.")
        };
        var targetDateIso = CorePlugin.Required<string>(data, "targetDateIso");
        ValidateTargetDate(targetDateIso);
        var targetTimeOfDay = CorePlugin.Required<string>(data, "targetTimeOfDay");
        ValidateTimeOfDay(targetTimeOfDay);
        var repeatAnnually = CorePlugin.Required<bool>(data, "repeatAnnually");
        var showSeconds = CorePlugin.Required<bool>(data, "showSeconds");
        var showPercent = CorePlugin.Required<bool>(data, "showPercent");
        var accentRaw = CorePlugin.Required<string>(data, "accentColor");
        if (!Color.TryParse(accentRaw, out var accentColor))
            throw new JsonException($"Invalid accentColor: '{accentRaw}'.");
        var strokeThickness = CorePlugin.Required<double>(data, "strokeThickness");
        ValidateStrokeThickness(strokeThickness);
        var timeZoneId = CorePlugin.Required<string>(data, "timeZoneId");
        ValidateTimeZone(timeZoneId);

        countdown.Title = title;
        countdown.Mode = mode;
        countdown.DisplayStyle = displayStyle;
        countdown.TargetDateIso = targetDateIso;
        countdown.TargetTimeOfDay = targetTimeOfDay;
        countdown.RepeatAnnually = repeatAnnually;
        countdown.ShowSeconds = showSeconds;
        countdown.ShowPercent = showPercent;
        countdown.AccentColor = accentColor;
        countdown.StrokeThickness = strokeThickness;
        countdown.TimeZoneId = timeZoneId;
    }

    static void ValidateTargetDate(string? iso) {
        if (!string.IsNullOrWhiteSpace(iso) && !CountdownElement.TryParseTargetDate(iso, out _))
            throw new JsonException($"Invalid targetDateIso: '{iso}'.");
    }

    static void ValidateTimeOfDay(string? tod) {
        if (!CountdownElement.TryParseTimeOfDay(tod, out _))
            throw new JsonException($"Invalid targetTimeOfDay: '{tod}'.");
    }

    static void ValidateStrokeThickness(double value) {
        if (double.IsNaN(value) || value < CountdownElement.MinStrokeThickness || value > CountdownElement.MaxStrokeThickness)
            throw new JsonException($"Invalid strokeThickness: {value}.");
    }

    static void ValidateTimeZone(string timeZoneId) {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new JsonException("A countdown requires a time zone ID.");
    }
}
