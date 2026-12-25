using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Calendar;

public enum CalendarLayout { MonthGrid, WeekStrip }

public sealed partial class CalendarElement : Element, ITextElement {
    internal static readonly ModelField<CalendarLayout> LayoutField = new("layout", "布局",
        Properties.Enum(
            (CalendarLayout.MonthGrid, "月历网格"),
            (CalendarLayout.WeekStrip, "周历条")),
        CalendarLayout.MonthGrid, showInInspector: false);
    internal static readonly ModelField<DayOfWeek> FirstDayOfWeekField = new("firstDayOfWeek", "每周起始",
        Properties.Enum(
            (DayOfWeek.Monday, "周一"),
            (DayOfWeek.Sunday, "周日"))
            .WithValidator(static d => d is DayOfWeek.Monday or DayOfWeek.Sunday),
        DayOfWeek.Monday, showInInspector: false);
    internal static readonly ModelField<bool> ShowHeaderField = new("showHeader", "显示标题", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowWeekdayNamesField = new("showWeekdayNames", "显示星期", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowAdjacentMonthDaysField = new("showAdjacentMonthDays", "显示相邻月份日期", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> ShowLunarField = new("showLunar", "显示农历与节气", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<bool> HighlightWeekendsField = new("highlightWeekends", "高亮周末", Properties.Boolean, true, showInInspector: false);
    internal static readonly ModelField<Color> AccentColorField = new("accentColor", "强调色", Properties.Color, Color.Parse("#0078D4"), showInInspector: false);
    internal static readonly ModelField<string> TimeZoneIdField = new("timeZoneId", "时区", CoreProperties.TimeZone, TimeZoneInfo.Local.Id, showInInspector: false);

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
