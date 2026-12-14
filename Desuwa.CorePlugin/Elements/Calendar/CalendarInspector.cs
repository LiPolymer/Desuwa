using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Calendar;

public sealed class CalendarInspector : UserControl, IInspector<CalendarElement> {
    static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(zone => zone.Id != TimeZoneInfo.Local.Id)];
    static readonly string[] ZoneNames = Zones.Select((zone, index) =>
        index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName).ToArray();

    static readonly CalendarLayout[] LayoutValues = [CalendarLayout.MonthGrid, CalendarLayout.WeekStrip];
    static readonly SegmentedOption[] LayoutOptions = [
        new("月历网格", static () => new FASymbolIcon { Symbol = FASymbol.Calendar, FontSize = 15 }),
        new("周历条", static () => new FASymbolIcon { Symbol = FASymbol.CalendarWeek, FontSize = 15 })
    ];

    static readonly DayOfWeek[] FirstDayValues = [DayOfWeek.Monday, DayOfWeek.Sunday];
    static readonly string[] FirstDayLabels = ["周一", "周日"];

    readonly SegmentedChoice _layout = new(LayoutOptions);
    readonly ComboBox _firstDay = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = FirstDayLabels };
    readonly ToggleSwitch _showHeader = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _showWeekday = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _showAdjacent = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _showLunar = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _highlightWeekends = new() { OnContent = "开", OffContent = "关" };
    readonly StackPanel _adjacentRow;
    readonly ColorPicker _accentColor = new() {
        IsAlphaEnabled = false,
        IsAlphaVisible = false,
        IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly ComboBox _zoneBox = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        ItemsSource = ZoneNames
    };

    CalendarElement? _target;
    bool _refreshing;

    CalendarElement? Editing => _refreshing ? null : _target;

    public CalendarInspector() {
        AutomationProperties.SetName(_layout, "日历布局");
        AutomationProperties.SetName(_firstDay, "每周起始");
        AutomationProperties.SetName(_accentColor, "强调色");
        AutomationProperties.SetName(_zoneBox, "时区");

        _layout.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < LayoutValues.Length)
                target.Layout = LayoutValues[index];
        };
        _firstDay.SelectionChanged += (_, _) => {
            if (Editing is { } target && _firstDay.SelectedIndex >= 0 && _firstDay.SelectedIndex < FirstDayValues.Length)
                target.FirstDayOfWeek = FirstDayValues[_firstDay.SelectedIndex];
        };
        _showHeader.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowHeader = _showHeader.IsChecked == true;
        };
        _showWeekday.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowWeekdayNames = _showWeekday.IsChecked == true;
        };
        _showAdjacent.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowAdjacentMonthDays = _showAdjacent.IsChecked == true;
        };
        _showLunar.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowLunar = _showLunar.IsChecked == true;
        };
        _highlightWeekends.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.HighlightWeekends = _highlightWeekends.IsChecked == true;
        };
        _accentColor.ColorChanged += (_, e) => {
            if (Editing is { } target) target.AccentColor = e.NewColor;
        };
        _zoneBox.SelectionChanged += (_, _) => {
            var index = _zoneBox.SelectedIndex;
            if (Editing is { } target && index >= 0 && target.TimeZoneId != Zones[index].Id)
                target.TimeZoneId = Zones[index].Id;
        };

        _adjacentRow = ToggleRow("显示相邻月份", _showAdjacent);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("布局", _layout),
                Field("每周起始", _firstDay),
                ToggleRow("显示标题", _showHeader),
                ToggleRow("显示星期", _showWeekday),
                _adjacentRow,
                ToggleRow("显示农历与节气", _showLunar),
                ToggleRow("高亮周末", _highlightWeekends),
                Field("强调色", _accentColor),
                Field("时区", _zoneBox)
            }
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
            _firstDay.SelectedIndex = Array.IndexOf(FirstDayValues, target.FirstDayOfWeek);
            _showHeader.IsChecked = target.ShowHeader;
            _showWeekday.IsChecked = target.ShowWeekdayNames;
            _showAdjacent.IsChecked = target.ShowAdjacentMonthDays;
            _adjacentRow.IsVisible = target.Layout == CalendarLayout.MonthGrid;
            _showLunar.IsChecked = target.ShowLunar;
            _highlightWeekends.IsChecked = target.HighlightWeekends;
            _accentColor.Color = target.AccentColor;
            _zoneBox.SelectedIndex = Array.FindIndex(Zones, z => z.Id == target.TimeZoneId);
        } finally {
            _refreshing = false;
        }
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    static StackPanel ToggleRow(string label, ToggleSwitch toggle) {
        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = {
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                toggle
            }
        };
        Grid.SetColumn(toggle, 1);
        return new StackPanel { Children = { grid } };
    }
}
