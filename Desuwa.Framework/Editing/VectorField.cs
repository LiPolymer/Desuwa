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
    bool _isMixed;

    public event Action<Vector>? Edited;
    public event Action? DragStarted;
    public event Action? DragEnded;
    public event Action? DragCancelled;

    public bool IsRatioLocked {
        get => _ratio?.IsChecked == true;
        set { if (_ratio != null) _ratio.IsChecked = value; }
    }

    public bool IsMixed {
        get => _isMixed;
        set {
            _isMixed = value;
            if (_x is ScrubNumber sx) sx.IsMixed = value;
            if (_y is ScrubNumber sy) sy.IsMixed = value;
        }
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
        Func<string, RangeBase>? createAxis = null, Control? lockIcon = null, string format = "0.###") {
        if (allowRatio && min <= 0) throw new ArgumentOutOfRangeException(nameof(min));
        (_min, _max, _scale) = (min, max, displayScale);
        ColumnDefinitions = new ColumnDefinitions(allowRatio ? "*,Auto,*" : "*,*");
        ColumnSpacing = 4;
        _x = Axis("X", true);
        _y = Axis("Y", false);
        AddAxis(_x, 0);
        if (allowRatio) {
            _ratio = new ToggleButton {
                Content = lockIcon ?? new TextBlock { Text = "等比" },
                Width = 28, Height = 32, MinWidth = 0, MinHeight = 0,
                Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
            };
            _ratio.Classes.Add("ratioLock");
            ToolTip.SetTip(_ratio, "手动编辑时保持当前比例");
            AutomationProperties.SetName(_ratio, "锁定比例");
            SetColumn(_ratio, 1);
            Children.Add(_ratio);
        }
        AddAxis(_y, allowRatio ? 2 : 1);
        Value = new(Math.Clamp(0, min, max), Math.Clamp(0, min, max));

        void AddAxis(Control axis, int column) {
            SetColumn(axis, column);
            Children.Add(axis);
        }

        Control Axis(string label, bool x) {
            double scaledMin = min * displayScale;
            double scaledMax = max * displayScale;
            bool finiteRange = double.IsFinite(scaledMin) && double.IsFinite(scaledMax) && scaledMax > scaledMin;
            double safeStep = step > 0 && double.IsFinite(step) ? step : 0.1;
            var axis = createAxis?.Invoke(label) ?? new ScrubNumber {
                Label = label,
                ShowFill = finiteRange && scaledMax - scaledMin <= 1000,
                DragStep = safeStep,
                LargeChange = safeStep * 10,
                Format = format,
                MinWidth = 0
            };
            axis.Minimum = scaledMin;
            axis.Maximum = scaledMax;
            axis.SmallChange = safeStep;
            if (axis is ScrubNumber scrub) {
                scrub.DragStarted += () => DragStarted?.Invoke();
                scrub.DragEnded += () => DragEnded?.Invoke();
                scrub.DragCancelled += () => DragCancelled?.Invoke();
                scrub.ValueCommitted += v => Change(x, v);
            } else {
                axis.ValueChanged += (_, e) => Change(x, e.NewValue);
            }
            return axis;
        }
    }

    static void SetAxis(Control axis, double n) => ((RangeBase)axis).Value = n;

    void Change(bool x, double displayValue) {
        if (_updating) return;
        bool wasMixed = _isMixed;
        var previous = _value;
        var n = Math.Clamp(displayValue / _scale, _min, _max);
        if (wasMixed) IsMixed = false;
        if (IsRatioLocked) {
            var factor = Math.Clamp(n / (x ? previous.X : previous.Y),
                _min / Math.Min(previous.X, previous.Y), _max / Math.Max(previous.X, previous.Y));
            Value = new(Math.Clamp(previous.X * factor, _min, _max), Math.Clamp(previous.Y * factor, _min, _max));
        } else Value = x ? new(n, previous.Y) : new(previous.X, n);
        if (wasMixed || previous != Value) Edited?.Invoke(Value);
    }
}
