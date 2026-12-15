using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

internal sealed class DayCurvePanel : StackPanel {
    readonly NumberProperty _field;
    readonly DayProgress _day;
    readonly DayCurvePlot _plot;
    readonly TextBlock _output = new() { FontSize = 16, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _hint = new() { FontSize = 12, Opacity = .8 };
    readonly TextBlock _interval = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button _interpolation = new();
    readonly Button _record = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly WrapPanel _points = new() { ItemSpacing = 6, LineSpacing = 4 };
    ImmutableArray<DayKey> _listed;

    internal DayCurvePanel(NumberProperty field, DayProgress day) {
        _field = field;
        _day = day;
        Width = 350;
        Spacing = 8;
        _plot = new DayCurvePlot(field, day);
        Children.Add(Row(new TextBlock { Text = field.Label + " · 一天进度", FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center }, _output));
        Children.Add(_plot);
        Children.Add(_hint);
        Children.Add(Row(_interval, _interpolation));
        _interpolation.Click += (_, _) => {
            var key = _field.Keys[NumberProperty.SegmentAt(_field.Keys, _day.Current)];
            _field.SetKey(key.Time, key.Value, !key.Smooth);
        };
        _record.Click += (_, _) => {
            var now = _day.Current;
            _day.Preview = now;
            if (_field.HasKey(now))
                _field.RemoveKey(now);
            else
                _field.SetKey(now, now[_field]);
        };
        var live = new Button { Content = "现在" };
        live.Click += (_, _) => _day.Preview = null;
        Children.Add(new ScrollViewer { Content = _points, MaxHeight = 68 });
        Children.Add(Row(_record, live));
        Children.Add(new Separator());
        Refresh();
    }

    static Control Row(Control left, Control right) {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { left, right } };
    }

    internal void Refresh() {
        var frame = _day.SampleFrame;
        string Format(double value) => $"{value * _field.DisplayScale:0.###}{_field.Unit}";
        var mode = _day.Preview == null ? "本地" : "预览";
        _output.Text = $"{mode} {frame}  ·  {Format(frame[_field])}";
        _hint.Text = _plot.Moving is { } edit
            ? $"移至 {edit.Time}  ·  {Format(edit.Value)}     松手保存，Esc 取消"
            : "拖空白预览，拖圆点改曲线。按住 Shift 对齐整点。";
        _plot.InvalidateVisual();
        var points = _plot.Points;
        int segment = NumberProperty.SegmentAt(points, frame);
        var a = points[segment];
        var b = points[(segment + 1) % points.Length];
        _interval.Text = points.Length == 1 ? "换个时间再记录一点" : $"{a.Time} → {b.Time}";
        _interpolation.IsEnabled = points.Length > 1;
        _interpolation.Content = a.Smooth ? "柔和过渡" : "直线过渡";
        ToolTip.SetTip(_interpolation, a.Smooth ? "将本段改为直线" : "让本段缓入缓出");
        bool keyed = a.Time.Minute == frame.Minute;
        _record.IsEnabled = !keyed || points.Length > 1;
        _record.Content = keyed ? $"删除 {frame} 的关键点" : $"记录 {frame} · {Format(frame[_field])}";
        if (_listed == points)
            return;
        _listed = points;
        _points.Children.Clear();
        foreach (var key in _listed) {
            var button = new Button { Content = key.Time.ToString(), Padding = new Thickness(9, 4), FontSize = 12 };
            AutomationProperties.SetName(button, $"转到 {key.Time}");
            ToolTip.SetTip(button, Format(key.Value));
            button.Click += (_, _) => _day.Preview = key.Time;
            _points.Children.Add(button);
        }
    }
}
