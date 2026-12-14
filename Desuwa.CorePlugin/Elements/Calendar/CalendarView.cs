using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.CorePlugin.Elements.Calendar;

public sealed class CalendarView : UserControl, IElementView<CalendarElement> {
    static readonly string[] WeekdayNamesMonday = ["一", "二", "三", "四", "五", "六", "日"];
    static readonly string[] WeekdayNamesSunday = ["日", "一", "二", "三", "四", "五", "六"];

    readonly StackPanel _root = new() { Spacing = 8 };
    readonly Grid _headerGrid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
    readonly TextBlock _headerTitle = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _headerSub = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.62 };
    readonly UniformGrid _weekdayGrid = new() { Columns = 7 };
    readonly UniformGrid _daysGrid = new() { Columns = 7 };

    ClockService? _service;
    CalendarElement? _element;
    ElementContext? _context;
    SceneWakeup? _midnightWakeup;
    TimeZoneInfo? _zone;
    IDisposable? _foregroundBinding;
    DateOnly? _renderedDate;

    public CalendarView() {
        _headerGrid.Children.Add(_headerTitle);
        _headerGrid.Children.Add(_headerSub);
        Grid.SetColumn(_headerSub, 1);

        _root.Children.Add(_headerGrid);
        _root.Children.Add(_weekdayGrid);
        _root.Children.Add(_daysGrid);
        Content = _root;
    }

    public void Mount(CalendarElement element, ElementContext context) {
        _service = context.Services.GetService(typeof(ClockService)) as ClockService
            ?? throw new InvalidOperationException("A calendar requires the session clock service.");
        _element = element;
        _context = context;
        _foregroundBinding = this.Bind(ForegroundProperty, this.GetResourceObservable("TextFillColorPrimaryBrush"));
        TimeZoneInfo.TryFindSystemTimeZoneById(element.TimeZoneId, out _zone);

        if (context.Purpose != ScenePurpose.Thumbnail)
            _midnightWakeup = context.Clock.CreateWakeup(OnMidnightWakeup);

        element.PropertyChanged += OnSettingsChanged;
        context.PausedChanged += OnPausedChanged;
        PropertyChanged += OnStylePropertyChanged;

        Rebuild(force: true);
        ScheduleMidnightWakeup();
    }

    public void Unmount() {
        _midnightWakeup?.Dispose();
        _midnightWakeup = null;
        PropertyChanged -= OnStylePropertyChanged;
        if (_context is not null)
            _context.PausedChanged -= OnPausedChanged;
        if (_element is not null)
            _element.PropertyChanged -= OnSettingsChanged;
        _foregroundBinding?.Dispose();
        _foregroundBinding = null;
        _element = null;
        _context = null;
        _service = null;
        _zone = null;
        _renderedDate = null;
    }

    void OnPausedChanged(bool paused) {
        if (paused) {
            _midnightWakeup?.Cancel();
        } else {
            Rebuild(force: false);
            ScheduleMidnightWakeup();
        }
    }

    void OnMidnightWakeup() {
        Rebuild(force: false);
        ScheduleMidnightWakeup();
    }

    void ScheduleMidnightWakeup() {
        if (_midnightWakeup is null || _service is null || _context is not { IsPaused: false } || _zone is null)
            return;
        if (_context.Purpose == ScenePurpose.Thumbnail)
            return;

        var delay = CalendarElement.GetDelayUntilNextMidnight(_service.UtcNow, _zone);
        _midnightWakeup.Schedule(delay);
    }

    void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        if (e.PropertyName == nameof(CalendarElement.TimeZoneId)) {
            TimeZoneInfo.TryFindSystemTimeZoneById(_element.TimeZoneId, out _zone);
            ScheduleMidnightWakeup();
        }
        Rebuild(force: true);
    }

    void OnStylePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == TextStyle.FontFamilyProperty ||
            e.Property == TextStyle.FontSizeProperty ||
            e.Property == TextStyle.FontWeightProperty ||
            e.Property == TextStyle.FontStyleProperty ||
            e.Property == TextStyle.ForegroundProperty ||
            e.Property == ForegroundProperty) {
            Rebuild(force: true);
        }
    }

    void Rebuild(bool force) {
        if (_element is not { } element || _service is null)
            return;

        var zone = _zone ?? TimeZoneInfo.Local;
        var today = CalendarElement.GetToday(_service.UtcNow, zone);
        if (!force && _renderedDate == today)
            return;
        _renderedDate = today;

        var fontFamily = TextStyle.GetFontFamily(this);
        var baseSize = TextStyle.GetFontSize(this) ?? 13.5;
        var baseWeight = TextStyle.GetFontWeight(this) ?? FontWeight.Medium;
        var fontStyle = TextStyle.GetFontStyle(this) ?? FontStyle.Normal;
        var primaryBrush = TextStyle.GetForeground(this) ?? Foreground ?? Brushes.White;
        var accentBrush = new SolidColorBrush(element.AccentColor);
        var accentTextBrush = GetContrastBrush(element.AccentColor);
        var weekendBrush = new SolidColorBrush(element.AccentColor, 0.85);

        // Header
        _headerGrid.IsVisible = element.ShowHeader;
        if (element.ShowHeader) {
            _headerTitle.Text = $"{today.Year}年{today.Month}月";
            ApplyTextStyle(_headerTitle, fontFamily, baseSize * 1.15, FontWeight.SemiBold, fontStyle, primaryBrush);

            if (element.ShowLunar) {
                var todayLunar = ChineseLunarHelper.GetInfo(today);
                _headerSub.Text = string.IsNullOrEmpty(todayLunar.YearGanZhi)
                    ? string.Empty
                    : $"{todayLunar.YearGanZhi} · {todayLunar.MonthLabel}";
                _headerSub.IsVisible = !string.IsNullOrEmpty(_headerSub.Text);
                ApplyTextStyle(_headerSub, fontFamily, Math.Max(9, baseSize * 0.78), FontWeight.Normal, fontStyle, primaryBrush);
            } else {
                _headerSub.IsVisible = false;
            }
        }

        // Weekday names
        _weekdayGrid.IsVisible = element.ShowWeekdayNames;
        _weekdayGrid.Children.Clear();
        if (element.ShowWeekdayNames) {
            var names = element.FirstDayOfWeek == DayOfWeek.Monday ? WeekdayNamesMonday : WeekdayNamesSunday;
            for (int i = 0; i < 7; i++) {
                var dow = (DayOfWeek)(((int)element.FirstDayOfWeek + i) % 7);
                bool isWeekend = element.HighlightWeekends && (dow == DayOfWeek.Saturday || dow == DayOfWeek.Sunday);
                var label = new TextBlock {
                    Text = names[i],
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = isWeekend ? 0.85 : 0.55,
                    Margin = new Thickness(0, 0, 0, 2)
                };
                ApplyTextStyle(label, fontFamily, Math.Max(9, baseSize * 0.76), FontWeight.Medium, fontStyle,
                    isWeekend ? weekendBrush : primaryBrush);
                _weekdayGrid.Children.Add(label);
            }
        }

        // Day cells
        _daysGrid.Children.Clear();
        var (startDate, totalDays) = GetDateRange(today, element.Layout, element.FirstDayOfWeek);
        _daysGrid.Rows = totalDays / 7;

        double cellMinWidth = element.Layout == CalendarLayout.WeekStrip ? 42 : 36;
        var cellPadding = element.Layout == CalendarLayout.WeekStrip
            ? new Thickness(6, 6)
            : new Thickness(4, 4);

        for (int i = 0; i < totalDays; i++) {
            var date = startDate.AddDays(i);
            bool isToday = date == today;
            bool isCurrentMonth = date.Year == today.Year && date.Month == today.Month;
            bool isAdjacent = element.Layout == CalendarLayout.MonthGrid && !isCurrentMonth;

            if (isAdjacent && !element.ShowAdjacentMonthDays) {
                _daysGrid.Children.Add(new Border { MinWidth = cellMinWidth, Padding = cellPadding });
                continue;
            }

            bool isWeekend = element.HighlightWeekends && (date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday);

            var dayText = new TextBlock {
                Text = date.Day.ToString(),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            IBrush dayBrush = isToday
                ? accentTextBrush
                : isWeekend && !isAdjacent
                    ? weekendBrush
                    : primaryBrush;

            ApplyTextStyle(dayText, fontFamily, baseSize, isToday ? FontWeight.Bold : baseWeight, fontStyle, dayBrush);

            var cellStack = new StackPanel {
                Spacing = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dayText }
            };

            if (element.ShowLunar) {
                var lunar = ChineseLunarHelper.GetInfo(date);
                if (!string.IsNullOrEmpty(lunar.Label)) {
                    var lunarText = new TextBlock {
                        Text = lunar.Label,
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Opacity = isToday ? 0.92 : (lunar.IsHighlight ? 0.95 : 0.58)
                    };
                    var lunarBrush = isToday
                        ? accentTextBrush
                        : lunar.IsHighlight
                            ? accentBrush
                            : primaryBrush;
                    ApplyTextStyle(lunarText, fontFamily, Math.Max(8, baseSize * 0.65),
                        lunar.IsHighlight ? FontWeight.Medium : FontWeight.Normal, fontStyle, lunarBrush);
                    cellStack.Children.Add(lunarText);
                }
            }

            var cell = new Border {
                MinWidth = cellMinWidth,
                Padding = cellPadding,
                CornerRadius = new CornerRadius(element.Layout == CalendarLayout.WeekStrip ? 10 : 8),
                Background = isToday ? accentBrush : Brushes.Transparent,
                Opacity = isAdjacent ? 0.34 : 1.0,
                Child = cellStack
            };

            _daysGrid.Children.Add(cell);
        }

        _context?.InvalidatePresentation();
    }

    static (DateOnly Start, int Count) GetDateRange(DateOnly today, CalendarLayout layout, DayOfWeek firstDayOfWeek) {
        if (layout == CalendarLayout.WeekStrip) {
            int diff = ((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
            return (today.AddDays(-diff), 7);
        }

        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        int leading = ((int)firstOfMonth.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        int daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        int rows = (leading + daysInMonth + 6) / 7;
        return (firstOfMonth.AddDays(-leading), rows * 7);
    }

    static void ApplyTextStyle(TextBlock target, FontFamily? family, double size, FontWeight weight, FontStyle style, IBrush brush) {
        if (family is not null)
            target.FontFamily = family;
        else
            target.ClearValue(TextBlock.FontFamilyProperty);
        target.FontSize = size;
        target.FontWeight = weight;
        target.FontStyle = style;
        target.Foreground = brush;
    }

    static IBrush GetContrastBrush(Color color) {
        double luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
        return luminance > 0.62 ? new SolidColorBrush(Color.Parse("#181818")) : Brushes.White;
    }
}
