using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Calendar;

public enum CalendarLayout { MonthGrid, WeekStrip }

public sealed partial class CalendarElement : Element, ITextElement {
    internal static readonly ModelField<bool> ShowHeaderField = new("showHeader", "显示标题", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowWeekdayNamesField = new("showWeekdayNames", "显示星期", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowAdjacentMonthDaysField = new("showAdjacentMonthDays", "显示相邻月份日期", true, ShowInInspector: false);
    internal static readonly ModelField<bool> ShowLunarField = new("showLunar", "显示农历与节气", true, ShowInInspector: false);
    internal static readonly ModelField<bool> HighlightWeekendsField = new("highlightWeekends", "高亮周末", true, ShowInInspector: false);
    internal static readonly ModelField<Color> AccentColorField = new("accentColor", "强调色", Color.Parse("#0078D4"), ShowInInspector: false);

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ObservableProperty] public partial CalendarLayout Layout { get; set; } = CalendarLayout.MonthGrid;
    [ObservableProperty] public partial DayOfWeek FirstDayOfWeek { get; set; } = DayOfWeek.Monday;
    [ObservableProperty] public partial bool ShowHeader { get; set; } = true;
    [ObservableProperty] public partial bool ShowWeekdayNames { get; set; } = true;
    [ObservableProperty] public partial bool ShowAdjacentMonthDays { get; set; } = true;
    [ObservableProperty] public partial bool ShowLunar { get; set; } = true;
    [ObservableProperty] public partial bool HighlightWeekends { get; set; } = true;
    [ObservableProperty] public partial Color AccentColor { get; set; } = Color.Parse("#0078D4");
    [ObservableProperty] public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

    internal static CalendarElement CreateDefault() => CardDefaults.Apply(new CalendarElement(), 16, 14);

    internal static DateOnly GetToday(DateTimeOffset utcNow, TimeZoneInfo zone) {
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        return DateOnly.FromDateTime(local.DateTime);
    }

    internal static TimeSpan GetDelayUntilNextMidnight(DateTimeOffset utcNow, TimeZoneInfo zone) {
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        var nextMidnightLocal = local.Date.AddDays(1);
        var nextMidnightUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nextMidnightLocal, DateTimeKind.Unspecified), zone);
        var delay = nextMidnightUtc - utcNow.UtcDateTime + TimeSpan.FromMilliseconds(50);
        return delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
    }
}

internal static class CalendarState {
    internal static void Write(CalendarElement calendar, JsonObject data) {
        ValidateTimeZone(calendar.TimeZoneId);
        data["layout"] = calendar.Layout switch {
            CalendarLayout.MonthGrid => "monthGrid",
            CalendarLayout.WeekStrip => "weekStrip",
            _ => throw new JsonException("Invalid calendar layout.")
        };
        data["firstDayOfWeek"] = calendar.FirstDayOfWeek switch {
            DayOfWeek.Monday => "monday",
            DayOfWeek.Sunday => "sunday",
            _ => throw new JsonException("Invalid firstDayOfWeek.")
        };
        data["timeZoneId"] = calendar.TimeZoneId;
    }

    internal static void Read(CalendarElement calendar, JsonObject data) {
        var layout = CorePlugin.Required<string>(data, "layout") switch {
            "monthGrid" => CalendarLayout.MonthGrid,
            "weekStrip" => CalendarLayout.WeekStrip,
            _ => throw new JsonException("Invalid calendar layout.")
        };
        var firstDayOfWeek = CorePlugin.Required<string>(data, "firstDayOfWeek") switch {
            "monday" => DayOfWeek.Monday,
            "sunday" => DayOfWeek.Sunday,
            _ => throw new JsonException("Invalid firstDayOfWeek.")
        };
        var timeZoneId = CorePlugin.Required<string>(data, "timeZoneId");
        ValidateTimeZone(timeZoneId);

        calendar.Layout = layout;
        calendar.FirstDayOfWeek = firstDayOfWeek;
        calendar.TimeZoneId = timeZoneId;
    }

    static void ValidateTimeZone(string timeZoneId) {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new JsonException("A calendar requires a time zone ID.");
    }
}
