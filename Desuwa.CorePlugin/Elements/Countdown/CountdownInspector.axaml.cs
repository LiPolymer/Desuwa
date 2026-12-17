using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Countdown;

public sealed partial class CountdownInspector : UserControl, IInspector<CountdownElement> {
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
        new("数字", static () => new FluentIcon { Icon = Icon.NumberRow, FontSize = 15 }),
        new("进度条", static () => new FluentIcon { Icon = Icon.LineHorizontal1, FontSize = 15 }),
        new("圆环", static () => new FluentIcon { Icon = Icon.Circle, FontSize = 15 })
    ];

    readonly SegmentedChoice _styleChoice = new(StyleOptions);
    CountdownElement? _target;
    bool _refreshing;

    CountdownElement? Editing => _refreshing ? null : _target;

    public CountdownInspector() {
        InitializeComponent();
        StyleHost.Content = _styleChoice;
        ModeBox.ItemsSource = ModeLabels;
        Zone.ItemsSource = ZoneNames;
        ThicknessBox.Minimum = CountdownElement.MinStrokeThickness;
        ThicknessBox.Maximum = CountdownElement.MaxStrokeThickness;
        AutomationProperties.SetName(TitleBox, "标题");
        AutomationProperties.SetName(ModeBox, "模式");
        AutomationProperties.SetName(_styleChoice, "显示样式");
        AutomationProperties.SetName(DatePicker, "目标日期");
        AutomationProperties.SetName(TimeBox, "目标时间");
        AutomationProperties.SetName(ThicknessBox, "线条粗细");
        AutomationProperties.SetName(AccentColor, "强调色");
        AutomationProperties.SetName(Zone, "时区");

        TitleBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Title = TitleBox.Text ?? string.Empty;
        };
        ModeBox.SelectionChanged += (_, _) => {
            if (Editing is { } target && ModeBox.SelectedIndex >= 0 && ModeBox.SelectedIndex < ModeValues.Length)
                target.Mode = ModeValues[ModeBox.SelectedIndex];
        };
        _styleChoice.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < StyleValues.Length)
                target.DisplayStyle = StyleValues[index];
        };
        DatePicker.SelectedDateChanged += (_, _) => {
            if (Editing is { } target)
                CommitTargetDate(target);
        };
        TimeBox.TextChanged += (_, _) => {
            if (Editing is not { } target)
                return;
            var text = TimeBox.Text?.Trim() ?? string.Empty;
            if (CountdownElement.TryParseTimeOfDay(text, out var tod)) {
                string normalized = tod.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (target.Mode == CountdownMode.DailyTime)
                    target.TargetTimeOfDay = normalized;
                else if (target.Mode == CountdownMode.TargetDate)
                    CommitTargetDate(target);
            }
        };
        RepeatSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.RepeatAnnually = RepeatSwitch.IsChecked == true;
        };
        SecondsSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowSeconds = SecondsSwitch.IsChecked == true;
        };
        PercentSwitch.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowPercent = PercentSwitch.IsChecked == true;
        };
        ThicknessBox.ValueChanged += (_, e) => {
            if (Editing is { } target && !double.IsNaN(e.NewValue))
                target.StrokeThickness = Math.Clamp(e.NewValue, CountdownElement.MinStrokeThickness, CountdownElement.MaxStrokeThickness);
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
        if (DatePicker.SelectedDate is not { } date) {
            target.TargetDateIso = string.Empty;
            return;
        }
        var tod = CountdownElement.TryParseTimeOfDay(TimeBox.Text, out var parsed)
            ? parsed
            : TimeOnly.MinValue;
        var dt = date.Date + tod.ToTimeSpan();
        target.TargetDateIso = dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    }

    void Refresh(CountdownElement target) {
        _refreshing = true;
        try {
            if (TitleBox.Text != target.Title)
                TitleBox.Text = target.Title;
            ModeBox.SelectedIndex = Array.IndexOf(ModeValues, target.Mode);
            _styleChoice.SelectedIndex = Array.IndexOf(StyleValues, target.DisplayStyle);

            bool isTargetDate = target.Mode == CountdownMode.TargetDate;
            bool isDailyTime = target.Mode == CountdownMode.DailyTime;
            DateSection.IsVisible = isTargetDate;
            TimeSection.IsVisible = isTargetDate || isDailyTime;
            RepeatRow.IsVisible = isTargetDate;
            SecondsRow.IsVisible = isTargetDate || isDailyTime || !target.ShowPercent;
            VisualSection.IsVisible = target.DisplayStyle != CountdownDisplayStyle.Digital;

            if (isTargetDate) {
                if (CountdownElement.TryParseTargetDate(target.TargetDateIso, out var dt)) {
                    DatePicker.SelectedDate = dt.Date;
                    var todText = dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                    if (TimeBox.Text != todText)
                        TimeBox.Text = todText;
                } else {
                    DatePicker.SelectedDate = null;
                    if (string.IsNullOrEmpty(TimeBox.Text))
                        TimeBox.Text = "00:00";
                }
            } else if (isDailyTime && TimeBox.Text != target.TargetTimeOfDay) {
                TimeBox.Text = target.TargetTimeOfDay;
            }

            RepeatSwitch.IsChecked = target.RepeatAnnually;
            SecondsSwitch.IsChecked = target.ShowSeconds;
            PercentSwitch.IsChecked = target.ShowPercent;
            ThicknessBox.Value = target.StrokeThickness;
            AccentColor.Color = target.AccentColor;
            Zone.SelectedIndex = Array.FindIndex(Zones, z => z.Id == target.TimeZoneId);
        } finally {
            _refreshing = false;
        }
    }
}
