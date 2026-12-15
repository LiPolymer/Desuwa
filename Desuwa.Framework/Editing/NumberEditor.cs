using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

// A numeric field has one write path, whether changed by typing, the spinner or a slider.
internal sealed class NumberEditor : StackPanel {
    readonly NumericUpDown _input;
    readonly Slider? _slider;
    readonly Button _source;
    readonly NumberProperty _number;
    readonly DayProgress _day;
    readonly double _factor;
    readonly Flyout _options = new();
    readonly Action<PropertyFrame, double>? _afterEdit;
    PropertyFrame? _draft;
    string? _draftText;
    bool _resumeLive;
    bool _refreshing;

    internal NumberEditor(NumberProperty number, DayProgress day, Action<PropertyFrame, double>? afterEdit) {
        _number = number;
        _day = day;
        _afterEdit = afterEdit;
        _factor = number.DisplayScale;
        var label = number.Unit.Length == 0 ? number.Label : $"{number.Label}（{number.Unit}）";
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var caption = new TextBlock {
            Text = number.Unit.Length == 0 ? number.Label : $"{number.Label} ({number.Unit})",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12
        };
        ToolTip.SetTip(caption, label);
        header.Children.Add(caption);
        _source = new Button {
            Padding = default, Width = 26, Height = 24, Background = Brushes.Transparent,
            BorderThickness = default, HorizontalContentAlignment = HorizontalAlignment.Center, Flyout = _options
        };
        Grid.SetColumn(_source, 1);
        header.Children.Add(_source);
        Children.Add(header);
        _options.Opening += (_, _) => _options.Content = Options();
        AutomationProperties.SetName(_source, $"{number.Label} · 值来源");

        _input = new NumericUpDown {
            Minimum = (decimal)(number.Minimum * _factor), Maximum = (decimal)(number.Maximum * _factor),
            Increment = (decimal)(number.Step * _factor), ClipValueToMinMax = true,
            FormatString = "0.###", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        // Leave room for a sign and all digits (e.g. -4095.75) in paired fields.
        _input.SizeChanged += (_, e) => _input.ShowButtonSpinner = e.NewSize.Width >= 160;
        AutomationProperties.SetName(_input, label);
        ToolTip.SetTip(_input, $"{label} · 上下方向键微调");
        _input.AddHandler(TextBox.TextChangingEvent, OnTextChanging);
        _input.AddHandler(KeyDownEvent, (_, e) => {
            if (_draft != null && e.Key is Key.Enter or Key.Escape) {
                FinishDraft(e.Key == Key.Enter);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        _input.LostFocus += (_, _) => FinishDraft(true);
        _input.ValueChanged += (_, e) => {
            if (_draft == null && e.NewValue is { } value)
                Edit(_day.Current, (double)value / _factor);
        };
        if (number.Slider) {
            _slider = new Slider {
                Minimum = number.Minimum * _factor, Maximum = number.Maximum * _factor,
                TickFrequency = number.Step * _factor, IsSnapToTickEnabled = true,
                SmallChange = number.Step * _factor, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(_slider, label);
            _slider.ValueChanged += (_, e) => Edit(_day.Current, e.NewValue / _factor);
            Children.Add(new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _input, _slider } });
        } else {
            Children.Add(_input);
        }
    }

    // A leading minus is already an edit even though it isn't a number yet.
    // Spins and programmatic refreshes show a formatted value, not a text draft.
    void OnTextChanging(object? sender, TextChangingEventArgs e) {
        if (_refreshing || e.Source is not TextBox { IsFocused: true } box)
            return;
        // NumericUpDown reformats invalid text before its LostFocus event.
        _draftText = box.Text;
        if (_draft != null || box.Text == _input.Value?.ToString(_input.FormatString, _input.NumberFormat))
            return;
        _draft = _day.Current;
        _resumeLive = _number.IsBound && _day.Preview == null;
        if (_resumeLive)
            _day.Preview = _draft;
    }

    void FinishDraft(bool commit) {
        if (_draft is not { } frame)
            return;
        if (commit && decimal.TryParse(_draftText, _input.ParsingNumberStyle, _input.NumberFormat, out var value))
            Edit(frame, (double)Math.Clamp(value, _input.Minimum, _input.Maximum) / _factor);
        else if (_resumeLive)
            _day.Preview = null;
        _draft = null;
        Refresh(restoreText: true);
    }

    void Edit(PropertyFrame frame, double value) {
        if (_refreshing)
            return;
        if (_number.IsBound)
            _day.Preview = frame;
        _number.Edit(frame, value);
        _afterEdit?.Invoke(frame, value);
    }

    internal void Refresh(bool restoreText = false) {
        _refreshing = true;
        var frame = _day.Current;
        var value = frame[_number] * _factor;
        if (_draft == null)
            _input.Value = (decimal)value;
        if (restoreText)
            _input.Text = _input.Value?.ToString(_input.FormatString, _input.NumberFormat);
        if (_slider != null)
            _slider.Value = value;
        _source.Content = !_number.IsBound ? "◇" : _number.HasKey(frame) ? "◆" : "◈";
        ToolTip.SetTip(_source, _number.IsBound
            ? $"一天进度 · {frame}，编辑数值会记录关键点" : "绑定一天进度或重置");
        _refreshing = false;
    }

    internal void Close() {
        FinishDraft(false);
        _options.Hide();
    }

    Control Options() {
        var panel = new StackPanel { Width = 225, Spacing = 6 };
        void ActionButton(Panel parent, string label, Action action) {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => {
                _options.Hide();
                action();
            };
            parent.Children.Add(button);
        }

        var frame = _day.Current;
        string Format(double value) => $"{value * _factor:0.###}{_number.Unit}";
        panel.Children.Add(new TextBlock { Text = $"{_number.Label} · {frame}", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock {
            Text = "绑定后，拖动编辑器顶部的时间，再改数值或拖动画布手柄，便会记录当天此刻的值。各点之间线性过渡，每天循环。",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8
        });
        if (!_number.IsBound) {
            ActionButton(panel, "绑定一天进度", () => {
                _day.Preview = frame;
                _number.SetKey(frame, _number.Literal);
            });
        } else {
            if (!_number.HasKey(frame))
                ActionButton(panel, $"记录 {frame} · {Format(frame[_number])}", () => _number.SetKey(frame, frame[_number]));
            else if (_number.Keys.Length > 1)
                ActionButton(panel, $"删除 {frame} 的关键点", () => _number.RemoveKey(frame));

            var list = new StackPanel { Spacing = 2 };
            foreach (var key in _number.Keys)
                ActionButton(list, $"转到 {key.Time}     {Format(key.Value)}", () => _day.Preview = key.Time);
            panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 152 });
            ActionButton(panel, $"解除绑定，恢复 {Format(_number.Literal)}", _number.Unbind);
        }

        ActionButton(panel, _number.IsBound ? "清除关键点并重置" : "恢复默认值", () => {
            _number.Reset();
            _afterEdit?.Invoke(_day.Current, _number.Literal);
        });
        return panel;
    }
}
