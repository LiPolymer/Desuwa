using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Controls;

internal sealed class AutoDimensionField : Grid {
    readonly FANumberBox _number;
    readonly CheckBox _auto;
    readonly double _min;
    readonly double _max;
    double _measuredValue;
    double _shownValue = double.NaN;
    bool _refreshing;

    internal event Action<double?>? ValueCommitted;

    internal AutoDimensionField(string label, double min, double max) {
        _min = min;
        _max = max;
        ColumnDefinitions = new ColumnDefinitions("56,*,Auto");
        ColumnSpacing = 10;

        var caption = new TextBlock {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        };

        _number = new FANumberBox {
            Minimum = min,
            Maximum = max,
            SmallChange = 1,
            LargeChange = 10,
            SimpleNumberFormat = "0.##",
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(_number, $"{label}（DIP）");

        _auto = new CheckBox {
            Content = "自动",
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(_auto, $"{label}自动");

        SetColumn(_number, 1);
        SetColumn(_auto, 2);
        Children.Add(caption);
        Children.Add(_number);
        Children.Add(_auto);

        _number.ValueChanged += (_, e) => {
            if (_refreshing || !double.IsFinite(e.NewValue))
                return;
            if (e.NewValue < _min || e.NewValue > _max)
                return;
            if (!double.IsNaN(_shownValue) && Math.Abs(e.NewValue - _shownValue) < 1e-6)
                return;
            _shownValue = e.NewValue;
            ValueCommitted?.Invoke(e.NewValue);
        };

        _auto.IsCheckedChanged += (_, _) => {
            if (_refreshing)
                return;
            if (_auto.IsChecked == true) {
                ValueCommitted?.Invoke(null);
            } else {
                var fallback = _measuredValue >= _min && double.IsFinite(_measuredValue)
                    ? Math.Clamp(Math.Round(_measuredValue, 2), _min, _max)
                    : _min;
                ValueCommitted?.Invoke(fallback);
            }
        };
    }

    internal void Update(double? committedValue, double measuredValue, bool isStretched, bool isPreviewing) {
        _refreshing = true;
        try {
            _measuredValue = measuredValue;
            double display = isStretched || committedValue is null
                ? measuredValue
                : committedValue.Value;
            double rounded = double.IsFinite(display) ? Math.Round(display, 2) : _min;
            rounded = Math.Clamp(rounded, _min, _max);

            _shownValue = rounded;
            _number.Value = rounded;

            if (isStretched) {
                _number.IsEnabled = false;
                _auto.IsEnabled = false;
                _auto.IsChecked = false;
            } else if (committedValue is null) {
                _number.IsEnabled = false;
                _auto.IsEnabled = !isPreviewing;
                _auto.IsChecked = true;
            } else {
                _number.IsEnabled = !isPreviewing;
                _auto.IsEnabled = !isPreviewing;
                _auto.IsChecked = false;
            }
        } finally {
            _refreshing = false;
        }
    }
}
