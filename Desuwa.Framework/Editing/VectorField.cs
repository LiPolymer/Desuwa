using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Desuwa.Framework.Editing;

/// <summary>Edits one pair in native units. The optional ratio lock only affects user edits of positive scales.</summary>
public sealed class VectorField : Grid {
    readonly ToggleButton? _ratio;
    readonly double _min, _max, _scale;
    readonly Control _x, _y;
    Vector _value;
    bool _updating;

    public event Action<Vector>? Edited;
    public bool IsRatioLocked {
        get => _ratio?.IsChecked == true;
        set { if (_ratio != null) _ratio.IsChecked = value; }
    }

    public Vector Value {
        get => _value;
        set {
            _value = value;
            _updating = true;
            try {
                SetAxis(_x, value.X * _scale);
                SetAxis(_y, value.Y * _scale);
            } finally { _updating = false; }
        }
    }

    public VectorField(double min, double max, double step = 1, double displayScale = 1, bool allowRatio = false,
        Func<string, RangeBase>? createAxis = null, Control? lockIcon = null) {
        if (allowRatio && min <= 0) throw new ArgumentOutOfRangeException(nameof(min));
        (_min, _max, _scale) = (min, max, displayScale);
        ColumnDefinitions = new ColumnDefinitions(allowRatio ? "*,Auto,*" : "*,*");
        ColumnSpacing = 4;
        _x = Axis("X", true);
        _y = Axis("Y", false);
        AddAxis(_x, "X", 0);
        if (allowRatio) {
            _ratio = new ToggleButton { Content = lockIcon ?? new TextBlock { Text = "等比" },
                Padding = new Thickness(4), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(_ratio, "手动编辑时保持当前比例");
            AutomationProperties.SetName(_ratio, "锁定比例");
            SetColumn(_ratio, 1);
            Children.Add(_ratio);
        }
        AddAxis(_y, "Y", allowRatio ? 2 : 1);
        Value = new(Math.Clamp(0, min, max), Math.Clamp(0, min, max));

        void AddAxis(Control axis, string label, int column) {
            SetColumn(axis, column);
            Children.Add(axis);
            if (axis is not NumericUpDown) return;
            var prefix = new TextBlock {
                Text = label, FontSize = 11, Opacity = .6, IsHitTestVisible = false,
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            SetColumn(prefix, column);
            Children.Add(prefix);
        }

        Control Axis(string label, bool x) {
            if (createAxis != null) {
                var axis = createAxis(label);
                axis.Maximum = max * displayScale;
                axis.Minimum = min * displayScale;
                axis.SmallChange = step;
                axis.ValueChanged += (_, e) => Change(x, e.NewValue);
                return axis;
            }
            var field = new NumericUpDown {
                MinWidth = 0, ShowButtonSpinner = false, Increment = (decimal)step,
                Minimum = DecimalValue(min * displayScale), Maximum = DecimalValue(max * displayScale),
                Padding = new Thickness(18, 2, 3, 2), FormatString = "G"
            };
            ToolTip.SetTip(field, label);
            AutomationProperties.SetName(field, label);
            field.ValueChanged += (_, e) => { if (e.NewValue is { } v) Change(x, (double)v); };
            return field;
        }
    }

    static decimal DecimalValue(double n) => n >= (double)decimal.MaxValue ? decimal.MaxValue :
        n <= (double)decimal.MinValue ? decimal.MinValue : (decimal)n;

    static void SetAxis(Control axis, double n) {
        if (axis is RangeBase range) range.Value = n;
        else {
            var number = (NumericUpDown)axis;
            if (Math.Abs(n) < (double)decimal.MaxValue) number.Value = (decimal)n;
            else { number.Value = null; number.Text = n.ToString("G"); }
        }
    }

    void Change(bool x, double displayValue) {
        if (_updating) return;
        var previous = _value;
        var n = Math.Clamp(displayValue / _scale, _min, _max);
        if (IsRatioLocked) {
            var factor = Math.Clamp(n / (x ? previous.X : previous.Y),
                _min / Math.Min(previous.X, previous.Y), _max / Math.Max(previous.X, previous.Y));
            Value = new(Math.Clamp(previous.X * factor, _min, _max), Math.Clamp(previous.Y * factor, _min, _max));
        } else Value = x ? new(n, previous.Y) : new(previous.X, n);
        if (previous != Value) Edited?.Invoke(Value);
    }
}
