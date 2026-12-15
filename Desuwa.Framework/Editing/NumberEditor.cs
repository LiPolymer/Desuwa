using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

// A numeric field has one write path, whether changed by typing, the spinner or a slider.
internal sealed class NumberEditor : StackPanel {
    readonly NumericUpDown _input;
    readonly Slider? _slider;
    readonly Button _source;
    readonly NumberProperty _number;
    readonly SceneExpressions _scope;
    ExpressionNode? _observed;
    IDisposable? _subscription;
    readonly DayProgress _day;
    readonly double _factor;
    readonly Flyout _options = new();
    readonly Action<PropertyFrame, double>? _afterEdit;
    PropertyFrame? _draft;
    string? _draftText;
    bool _resumeLive;
    bool _refreshing;

    internal NumberEditor(NumberProperty number, SceneExpressions scope, Action<PropertyFrame, double>? afterEdit) {
        _number = number;
        _scope = scope;
        _day = scope.Day;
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
        if (_refreshing || _number.Expression != null)
            return;
        if (_number.IsBound)
            _day.Preview = frame;
        _number.Edit(frame, value);
        _afterEdit?.Invoke(frame, value);
    }

    internal void Refresh(bool restoreText = false) {
        _refreshing = true;
        var expression = _number.Expression;
        if (_observed != expression) {
            _subscription?.Dispose();
            _observed = expression;
            _subscription = expression == null ? null : _scope.Observe(expression, () => Refresh());
        }
        var frame = _scope.Frame;
        var value = frame[_number] * _factor;
        _input.IsReadOnly = expression != null;
        if (_slider != null)
            _slider.IsEnabled = expression == null;
        if (_draft == null)
            _input.Value = (decimal)value;
        if (restoreText)
            _input.Text = _input.Value?.ToString(_input.FormatString, _input.NumberFormat);
        if (_slider != null)
            _slider.Value = value;
        var glyph = expression != null ? "ƒ" : !_number.IsBound ? "◇" : _number.HasKey(frame) ? "◆" : "◈";
        bool showLabel = _number.IsBound && _number.Slider;
        _source.Width = showLabel ? 66 : 26;
        _source.Content = showLabel ? (expression == null ? $"{glyph} 曲线" : $"{glyph} 表达式") : glyph;
        ToolTip.SetTip(_source, expression != null ? "编辑数值表达式 · 绑定时不能直接改数值"
            : _number.IsBound ? $"点击编辑曲线 · {frame}，编辑数值会记录关键点" : "绑定表达式、一天进度或重置");
        if (_options.IsOpen && _number.IsBound && _options.Content is DayCurvePanel curve)
            curve.Refresh();
        _refreshing = false;
    }

    internal void Close() {
        FinishDraft(false);
        _options.Hide();
        _subscription?.Dispose();
        _subscription = null;
        _observed = null;
    }

    Control ExpressionOptions() {
        var fields = new StackPanel { Width = 350, Spacing = 8 };
        fields.Children.Add(new TextBlock { Text = $"{_number.Label} · 数值表达式", FontWeight = FontWeight.SemiBold });
        if (!_number.Keys.IsEmpty) {
            fields.Children.Add(new TextBlock { Text = "应用后以表达式取代此属性的旧关键点。",
                TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        }
        var edit = new ExpressionEditor(_scope, ExpressionType.Number, _number.Expression, expression => {
            _number.Bind(expression);
            _options.Hide();
            return null;
        });
        fields.Children.Add(edit);
        if (_number.Expression != null) {
            var unbind = new Button { Content = "解除绑定，恢复原值" };
            unbind.Click += (_, _) => {
                _options.Hide();
                _number.Unbind();
            };
            fields.Children.Add(unbind);
            var reset = new Button { Content = "恢复默认值" };
            reset.Click += (_, _) => {
                _options.Hide();
                _number.Reset();
                _afterEdit?.Invoke(_day.Current, _number.Literal);
            };
            fields.Children.Add(reset);
        }
        return fields;
    }

    Control Options() {
        if (_number.Expression != null)
            return ExpressionOptions();
        var panel = _number.IsBound ? new DayCurvePanel(_number, _day) : new StackPanel { Width = 245, Spacing = 6 };
        var expression = new Button { Content = "绑定数值表达式…" };
        expression.Click += (_, _) => _options.Content = ExpressionOptions();
        void ActionButton(Panel parent, string label, Action action) {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => {
                _options.Hide();
                action();
            };
            parent.Children.Add(button);
        }

        Panel actions = panel;
        var frame = _day.Current;
        string Format(double value) => $"{value * _factor:0.###}{_number.Unit}";
        if (!_number.IsBound) {
            panel.Children.Add(new TextBlock { Text = $"{_number.Label} · {frame}", FontWeight = FontWeight.SemiBold });
            panel.Children.Add(new TextBlock {
                Text = "让数值随一天的时间变化。绑定后，点击菱形编辑曲线；解除绑定时恢复原值。",
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8
            });
            ActionButton(panel, "绑定一天进度", () => {
                _day.Preview = frame;
                _number.SetKey(frame, _number.Literal);
            });
        } else {
            actions = new UniformGrid { Columns = 2, ColumnSpacing = 8 };
            panel.Children.Add(actions);
            ActionButton(actions, $"解除绑定，恢复 {Format(_number.Literal)}", _number.Unbind);
        }

        ActionButton(actions, _number.IsBound ? "清除关键点并重置" : "恢复默认值", () => {
            _number.Reset();
            _afterEdit?.Invoke(_day.Current, _number.Literal);
        });
        panel.Children.Add(expression);
        return panel;
    }
}
