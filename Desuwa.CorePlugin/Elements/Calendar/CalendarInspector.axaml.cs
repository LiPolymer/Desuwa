using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Calendar;

public sealed partial class CalendarInspector : UserControl, IInspector<CalendarElement> {
    static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(zone => zone.Id != TimeZoneInfo.Local.Id)];
    static readonly string[] ZoneNames = Zones.Select((zone, index) =>
        index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName).ToArray();

    static readonly CalendarLayout[] LayoutValues = [CalendarLayout.MonthGrid, CalendarLayout.WeekStrip];
    static readonly SegmentedOption[] LayoutOptions = [
        new("月历网格", static () => new FluentIcon { Icon = Icon.CalendarMonth, FontSize = 15 }),
        new("周历条", static () => new FluentIcon { Icon = Icon.CalendarWeekStart, FontSize = 15 })
    ];

    static readonly DayOfWeek[] FirstDayValues = [DayOfWeek.Monday, DayOfWeek.Sunday];
    static readonly string[] FirstDayLabels = ["周一", "周日"];

    readonly SegmentedChoice _layout = new(LayoutOptions);
    CalendarElement? _target;
    bool _refreshing;

    CalendarElement? Editing => _refreshing ? null : _target;

    public CalendarInspector() {
        InitializeComponent();
        LayoutHost.Content = _layout;
        FirstDay.ItemsSource = FirstDayLabels;
        Zone.ItemsSource = ZoneNames;
        AutomationProperties.SetName(_layout, "日历布局");
        AutomationProperties.SetName(FirstDay, "每周起始");
        AutomationProperties.SetName(AccentColor, "强调色");
        AutomationProperties.SetName(Zone, "时区");

        _layout.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < LayoutValues.Length)
                target.Layout = LayoutValues[index];
        };
        FirstDay.SelectionChanged += (_, _) => {
            if (Editing is { } target && FirstDay.SelectedIndex >= 0 && FirstDay.SelectedIndex < FirstDayValues.Length)
                target.FirstDayOfWeek = FirstDayValues[FirstDay.SelectedIndex];
        };
        ShowHeader.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowHeader = ShowHeader.IsChecked == true;
        };
        ShowWeekday.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowWeekdayNames = ShowWeekday.IsChecked == true;
        };
        ShowAdjacent.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowAdjacentMonthDays = ShowAdjacent.IsChecked == true;
        };
        ShowLunar.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowLunar = ShowLunar.IsChecked == true;
        };
        HighlightWeekends.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.HighlightWeekends = HighlightWeekends.IsChecked == true;
        };
        AccentColor.ColorChanged += (_, e) => {
            if (Editing is { } target) target.AccentColor = e.NewColor;
        };
        Zone.SelectionChanged += (_, _) => {
            var index = Zone.SelectedIndex;
            if (Editing is { } target && index >= 0 && target.TimeZoneId != Zones[index].Id)
                target.TimeZoneId = Zones[index].Id;
        };
    }

    public void Mount(CalendarElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((CalendarElement)sender!);

    void Refresh(CalendarElement target) {
        _refreshing = true;
        try {
            _layout.SelectedIndex = Array.IndexOf(LayoutValues, target.Layout);
            FirstDay.SelectedIndex = Array.IndexOf(FirstDayValues, target.FirstDayOfWeek);
            ShowHeader.IsChecked = target.ShowHeader;
            ShowWeekday.IsChecked = target.ShowWeekdayNames;
            ShowAdjacent.IsChecked = target.ShowAdjacentMonthDays;
            AdjacentRow.IsVisible = target.Layout == CalendarLayout.MonthGrid;
            ShowLunar.IsChecked = target.ShowLunar;
            HighlightWeekends.IsChecked = target.HighlightWeekends;
            AccentColor.Color = target.AccentColor;
            Zone.SelectedIndex = Array.FindIndex(Zones, z => z.Id == target.TimeZoneId);
        } finally {
            _refreshing = false;
        }
    }
}
