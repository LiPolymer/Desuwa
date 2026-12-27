using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Countdown;

internal static class CountdownInspectorHelpers {
    internal static Control CreateDateTimePickers(CountdownElement target, InspectorContext context) {
        var datePicker = new CalendarDatePicker {
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(datePicker, "目标日期");

        var timeBox = new TextBox {
            MinWidth = 0,
            PlaceholderText = "18:00"
        };
        AutomationProperties.SetName(timeBox, "目标时间");

        var dateSection = new StackPanel {
            Spacing = 4,
            Children = {
                new TextBlock { Text = "目标日期", FontSize = 12 },
                datePicker
            }
        };
        FieldHost.Identify(dateSection, target, CountdownElement.TargetDateIsoField.Id);
        var timeSection = new StackPanel {
            Spacing = 4,
            Children = {
                new TextBlock { Text = "目标时间（HH:mm）", FontSize = 12 },
                timeBox
            }
        };
        FieldHost.Identify(timeSection, target, target.Mode == CountdownMode.DailyTime
            ? CountdownElement.TargetTimeOfDayField.Id
            : CountdownElement.TargetDateIsoField.Id);
        var root = new StackPanel {
            Spacing = 6,
            Children = { dateSection, timeSection }
        };

        bool refreshing = false;

        void CommitTargetDate() {
            if (datePicker.SelectedDate is not { } date) {
                target.TargetDateIso = string.Empty;
                return;
            }
            var tod = CountdownElement.TryParseTimeOfDay(timeBox.Text, out var parsed)
                ? parsed
                : TimeOnly.MinValue;
            var dt = date.Date + tod.ToTimeSpan();
            target.TargetDateIso = dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        }

        datePicker.SelectedDateChanged += (_, _) => {
            if (!refreshing)
                CommitTargetDate();
        };
        timeBox.TextChanged += (_, _) => {
            if (refreshing) return;
            var text = timeBox.Text?.Trim() ?? string.Empty;
            if (CountdownElement.TryParseTimeOfDay(text, out var tod)) {
                string normalized = tod.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (target.Mode == CountdownMode.DailyTime)
                    target.TargetTimeOfDay = normalized;
                else if (target.Mode == CountdownMode.TargetDate)
                    CommitTargetDate();
            }
        };

        void Refresh() {
            refreshing = true;
            try {
                bool isTargetDate = target.Mode == CountdownMode.TargetDate;
                bool isDailyTime = target.Mode == CountdownMode.DailyTime;
                dateSection.IsVisible = isTargetDate;
                timeSection.IsVisible = isTargetDate || isDailyTime;
                root.IsVisible = isTargetDate || isDailyTime;
                FieldHost.Identify(timeSection, target, isDailyTime
                    ? CountdownElement.TargetTimeOfDayField.Id
                    : CountdownElement.TargetDateIsoField.Id);

                if (isTargetDate) {
                    if (CountdownElement.TryParseTargetDate(target.TargetDateIso, out var dt)) {
                        datePicker.SelectedDate = dt.Date;
                        var todText = dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                        if (timeBox.Text != todText)
                            timeBox.Text = todText;
                    } else {
                        datePicker.SelectedDate = null;
                        if (string.IsNullOrEmpty(timeBox.Text))
                            timeBox.Text = "00:00";
                    }
                } else if (isDailyTime && timeBox.Text != target.TargetTimeOfDay) {
                    timeBox.Text = target.TargetTimeOfDay;
                }
            } finally {
                refreshing = false;
            }
        }

        void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

        target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => target.PropertyChanged -= OnChanged);
        Refresh();
        return root;
    }
}
