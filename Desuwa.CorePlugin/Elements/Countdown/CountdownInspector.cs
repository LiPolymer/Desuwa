using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Countdown;

public sealed class CountdownInspector : UserControl, IInspector<CountdownElement> {
    static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(zone => zone.Id != TimeZoneInfo.Local.Id)];
    static readonly string[] ZoneNames = Zones.Select((zone, index) =>
        index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName).ToArray();

    static readonly CountdownMode[] ModeValues = [
        CountdownMode.TargetDate,
        CountdownMode.DailyTime,
        CountdownMode.DayProgress,
        CountdownMode.WeekProgress,
        CountdownMode.MonthProgress,
        CountdownMode.YearProgress
    ];
    static readonly string[] ModeLabels = [
        "目标日期", "每日定时", "今日进度", "本周进度", "本月进度", "今年进度"
    ];

    static readonly CountdownDisplayStyle[] StyleValues = [
        CountdownDisplayStyle.Digital,
        CountdownDisplayStyle.LinearBar,
        CountdownDisplayStyle.Ring
    ];
    static readonly SegmentedOption[] StyleOptions = [
        new("数字", static () => new FASymbolIcon { Symbol = FASymbol.Calculator, FontSize = 15 }),
        new("进度条", static () => new FASymbolIcon { Symbol = FASymbol.DockBottom, FontSize = 15 }),
        new("圆环", static () => new FASymbolIcon { Symbol = FluentGlyphs.CircleRing, FontSize = 15 })
    ];

    readonly TextBox _titleBox = new() { PlaceholderText = "例如：新年倒计时" };
    readonly ComboBox _modeBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ModeLabels };
    readonly SegmentedChoice _styleChoice = new(StyleOptions);
    readonly CalendarDatePicker _datePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _timeBox = new() { PlaceholderText = "18:00" };
    readonly ToggleSwitch _repeatSwitch = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _secondsSwitch = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _percentSwitch = new() { OnContent = "开", OffContent = "关" };
    readonly FANumberBox _thicknessBox = new() {
        Minimum = CountdownElement.MinStrokeThickness,
        Maximum = CountdownElement.MaxStrokeThickness,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
        SimpleNumberFormat = "0.#",
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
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

    readonly StackPanel _dateSection;
    readonly StackPanel _timeSection;
    readonly StackPanel _repeatRow;
    readonly StackPanel _secondsRow;
    readonly StackPanel _visualSection;

    CountdownElement? _target;
    bool _refreshing;

    CountdownElement? Editing => _refreshing ? null : _target;

    public CountdownInspector() {
        AutomationProperties.SetName(_titleBox, "标题");
        AutomationProperties.SetName(_modeBox, "模式");
        AutomationProperties.SetName(_styleChoice, "显示样式");
        AutomationProperties.SetName(_datePicker, "目标日期");
        AutomationProperties.SetName(_timeBox, "目标时间");
        AutomationProperties.SetName(_thicknessBox, "线条粗细");
        AutomationProperties.SetName(_accentColor, "强调色");
        AutomationProperties.SetName(_zoneBox, "时区");

        _titleBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Title = _titleBox.Text ?? string.Empty;
        };
        _modeBox.SelectionChanged += (_, _) => {
            if (Editing is { } target && _modeBox.SelectedIndex >= 0 && _modeBox.SelectedIndex < ModeValues.Length)
                target.Mode = ModeValues[_modeBox.SelectedIndex];
        };
        _styleChoice.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < StyleValues.Length)
                target.DisplayStyle = StyleValues[index];
        };
        _datePicker.SelectedDateChanged += (_, _) => {
            if (Editing is { } target)
                CommitTargetDate(target);
        };
        _timeBox.TextChanged += (_, _) => {
            if (Editing is not { } target)
                return;
            var text = _timeBox.Text?.Trim() ?? string.Empty;
            if (CountdownElement.TryParseTimeOfDay(text, out var tod)) {
                string normalized = tod.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (target.Mode == CountdownMode.DailyTime)
                    target.TargetTimeOfDay = normalized;
                else if (target.Mode == CountdownMode.TargetDate)
                    CommitTargetDate(target);
            }
        };
        _repeatSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.RepeatAnnually = _repeatSwitch.IsChecked == true;
        };
        _secondsSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowSeconds = _secondsSwitch.IsChecked == true;
        };
        _percentSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowPercent = _percentSwitch.IsChecked == true;
        };
        _thicknessBox.ValueChanged += (_, e) => {
            if (Editing is { } target && !double.IsNaN(e.NewValue))
                target.StrokeThickness = Math.Clamp(e.NewValue, CountdownElement.MinStrokeThickness, CountdownElement.MaxStrokeThickness);
        };
        _accentColor.ColorChanged += (_, e) => {
            if (Editing is { } target) target.AccentColor = e.NewColor;
        };
        _zoneBox.SelectionChanged += (_, _) => {
            var index = _zoneBox.SelectedIndex;
            if (Editing is { } target && index >= 0 && target.TimeZoneId != Zones[index].Id)
                target.TimeZoneId = Zones[index].Id;
        };

        _dateSection = Field("目标日期", _datePicker);
        _timeSection = Field("目标时间（HH:mm）", _timeBox);
        _repeatRow = ToggleRow("每年重复", _repeatSwitch);
        _secondsRow = ToggleRow("显示秒数", _secondsSwitch);
        _visualSection = new StackPanel {
            Spacing = 10,
            Children = {
                Field("线条粗细（DIP）", _thicknessBox),
                Field("强调色", _accentColor)
            }
        };

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("标题", _titleBox),
                Field("模式", _modeBox),
                Field("样式", _styleChoice),
                _dateSection,
                _timeSection,
                _repeatRow,
                _secondsRow,
                ToggleRow("显示百分比", _percentSwitch),
                _visualSection,
                Field("时区", _zoneBox)
            }
        };
    }

    public void Mount(CountdownElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((CountdownElement)sender!);

    void CommitTargetDate(CountdownElement target) {
        if (_datePicker.SelectedDate is not { } date) {
            target.TargetDateIso = string.Empty;
            return;
        }
        var tod = CountdownElement.TryParseTimeOfDay(_timeBox.Text, out var parsed)
            ? parsed
            : TimeOnly.MinValue;
        var dt = date.Date + tod.ToTimeSpan();
        target.TargetDateIso = dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    }

    void Refresh(CountdownElement target) {
        _refreshing = true;
        try {
            if (_titleBox.Text != target.Title)
                _titleBox.Text = target.Title;
            _modeBox.SelectedIndex = Array.IndexOf(ModeValues, target.Mode);
            _styleChoice.SelectedIndex = Array.IndexOf(StyleValues, target.DisplayStyle);

            bool isTargetDate = target.Mode == CountdownMode.TargetDate;
            bool isDailyTime = target.Mode == CountdownMode.DailyTime;
            _dateSection.IsVisible = isTargetDate;
            _timeSection.IsVisible = isTargetDate || isDailyTime;
            _repeatRow.IsVisible = isTargetDate;
            _secondsRow.IsVisible = isTargetDate || isDailyTime || !target.ShowPercent;
            _visualSection.IsVisible = target.DisplayStyle != CountdownDisplayStyle.Digital;

            if (isTargetDate) {
                if (CountdownElement.TryParseTargetDate(target.TargetDateIso, out var dt)) {
                    _datePicker.SelectedDate = dt.Date;
                    var todText = dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                    if (_timeBox.Text != todText)
                        _timeBox.Text = todText;
                } else {
                    _datePicker.SelectedDate = null;
                    if (string.IsNullOrEmpty(_timeBox.Text))
                        _timeBox.Text = "00:00";
                }
            } else if (isDailyTime && _timeBox.Text != target.TargetTimeOfDay) {
                _timeBox.Text = target.TargetTimeOfDay;
            }

            _repeatSwitch.IsChecked = target.RepeatAnnually;
            _secondsSwitch.IsChecked = target.ShowSeconds;
            _percentSwitch.IsChecked = target.ShowPercent;
            _thicknessBox.Value = target.StrokeThickness;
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
