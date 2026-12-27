using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Calendar;

public enum CalendarLayout { MonthGrid, WeekStrip }

[Element("calendar", "日历", "时间")]
public sealed partial class CalendarElement : Element, ITextElement {
    static readonly PropertyType<CalendarLayout> LayoutType = Properties.Enum(
        (CalendarLayout.MonthGrid, "月历网格"),
        (CalendarLayout.WeekStrip, "周历条"));
    static readonly PropertyType<DayOfWeek> FirstDayOfWeekType = Properties.Enum(
        (DayOfWeek.Monday, "周一"),
        (DayOfWeek.Sunday, "周日"))
        .WithValidator(static d => d is DayOfWeek.Monday or DayOfWeek.Sunday);

    bool IsMonthGrid => Layout == CalendarLayout.MonthGrid;

    public override PresentationActivity Activity => PresentationActivity.OnChange;

    [ModelProperty("layout", "布局", Type = nameof(LayoutType), ShowInInspector = false)]
    public partial CalendarLayout Layout { get; set; } = CalendarLayout.MonthGrid;
    [ModelProperty("firstDayOfWeek", "每周起始", Type = nameof(FirstDayOfWeekType), ShowInInspector = false)]
    public partial DayOfWeek FirstDayOfWeek { get; set; } = DayOfWeek.Monday;
    [ModelProperty("showHeader", "显示标题", ShowInInspector = false)]
    public partial bool ShowHeader { get; set; } = true;
    [ModelProperty("showWeekdayNames", "显示星期", ShowInInspector = false)]
    public partial bool ShowWeekdayNames { get; set; } = true;
    [ModelProperty("showAdjacentMonthDays", "显示相邻月份日期", ShowInInspector = false, Visible = nameof(IsMonthGrid))]
    public partial bool ShowAdjacentMonthDays { get; set; } = true;
    [ModelProperty("showLunar", "显示农历与节气", ShowInInspector = false)]
    public partial bool ShowLunar { get; set; } = true;
    [ModelProperty("highlightWeekends", "高亮周末", ShowInInspector = false)]
    public partial bool HighlightWeekends { get; set; } = true;
    [ModelProperty("accentColor", "强调色", ShowInInspector = false)]
    public partial Color AccentColor { get; set; } = Color.Parse("#0078D4");
    [ModelProperty("timeZoneId", "时区", Type = "CoreProperties.TimeZone", ShowInInspector = false)]
    public partial string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;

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
