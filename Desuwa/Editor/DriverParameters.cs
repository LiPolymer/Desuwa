using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    Control Parameters(DriverSlot slot, int index) {
        var driver = _model.Drivers[index];
        var source = _surface.Registry.FindDriverSource(driver.SourceId)!;
        var kind = driver.SourceId == DriverSources.Variable ? Variable(driver)!.Kind : source.OutputKind;
        var panel = new StackPanel { Spacing = 5 };
        var advanced = new StackPanel { Spacing = 5 };
        void Edit(Func<ValueDriver, ValueDriver> update, bool structural = false) {
            if (_disposed || index >= _model.Drivers.Count || !ReferenceEquals(driver, _model.Drivers[index]))
                return;
            var next = update(driver);
            if (driver == next)
                return;
            driver = next;
            _editingParameter = !structural;
            try {
                _model.Drivers = _model.Drivers.SetItem(index, next);
            } finally {
                _editingParameter = false;
            }
            // A quick edit can coexist with a pinned stack for the same field.
            if (!structural && _flyout.IsOpen && _stack != null) {
                if (TopLevel.GetTopLevel(panel) == _stack)
                    ShowSlot(slot);
                else
                    RefreshStack();
            }
        }
        void Number(StackPanel parent, string label, double value, double min, double max, double step,
            Func<ValueDriver, double, ValueDriver> change, string format = "0.###") {
            var box = new NumericUpDown {
                Minimum = (decimal)Math.Min(value, min), Maximum = (decimal)Math.Max(value, max),
                Increment = (decimal)step, FormatString = format, Value = (decimal)value, Width = 132
            };
            box.ValueChanged += (_, e) => {
                if (e.NewValue is { } n)
                    Edit(d => change(d, (double)n));
            };
            parent.Children.Add(Row(Label(label), box));
        }
        var modes = DriverMath.CompatibleCombines(slot.Kind, kind);
        if (modes.Count > 1) {
            var combo = new ComboBox {
                ItemsSource = modes.Select(DriverMath.CombineLabel).ToArray(),
                SelectedIndex = modes.ToList().IndexOf(driver.Combine), Width = 132
            };
            combo.SelectionChanged += (_, _) => {
                if (combo.SelectedIndex < 0 || modes[combo.SelectedIndex] == driver.Combine)
                    return;
                var mode = modes[combo.SelectedIndex];
                Edit(d => d with { Combine = mode, Amount = DriverMath.DefaultAmount(mode, slot) }, true);
            };
            advanced.Children.Add(Row(Label("合成方式"), combo));
        }
        string WithUnit(string label) => slot.Unit == "" ? label : $"{label} ({slot.Unit})";
        switch (driver.Combine) {
            case DriverCombine.Add:
                var scale = slot.DisplayScale;
                var limit = DriverMath.MaxAmount * scale;
                if (driver.SourceId == DriverSources.Hover && slot.ReadBase != null && Indices(slot).First() == index) {
                    var basis = slot.ReadBase(_model).AsNumber();
                    Number(panel, WithUnit("悬停目标"), (basis + driver.Amount) * scale,
                        Math.Max(slot.Min, basis - DriverMath.MaxAmount) * scale, Math.Min(slot.Max, basis + DriverMath.MaxAmount) * scale,
                        slot.SmallChange, (d, n) => d with { Amount = Math.Clamp(n / scale - slot.ReadBase(_model).AsNumber(), -DriverMath.MaxAmount, DriverMath.MaxAmount) }, slot.Format);
                } else {
                    Number(panel, WithUnit("幅度"), driver.Amount * scale, Math.Max(-limit, slot.MinAmount), Math.Min(limit, slot.MaxAmount),
                        slot.SmallChange, (d, n) => d with { Amount = n / scale }, slot.Format);
                }
                break;
            case DriverCombine.Multiply:
                Number(panel, "增幅 (%)", driver.Amount * 100, -10000, 10000, 1, (d, n) => d with { Amount = n / 100 });
                break;
            case DriverCombine.Threshold:
            case DriverCombine.Select when kind == DriverValueKind.Number:
                Number(panel, "触发阈值", driver.Amount, -100, 100, .05, (d, n) => d with { Amount = n });
                break;
            case DriverCombine.Lerp:
                Number(panel, "混合系数", driver.Amount, -10, 10, .1, (d, n) => d with { Amount = n });
                var color = new TextBox { Text = DriverValue.FormatColor(driver.ColorValue ?? Colors.White), Width = 132 };
                var swatch = new Border { Background = new SolidColorBrush(driver.ColorValue ?? Colors.White), Width = 22, Height = 22 };
                void CommitColor() {
                    if (Color.TryParse(color.Text, out var c)) {
                        Edit(d => d with { ColorValue = c });
                        swatch.Background = new SolidColorBrush(c);
                    } else {
                        color.Text = DriverValue.FormatColor(driver.ColorValue ?? Colors.White);
                    }
                }
                color.LostFocus += (_, _) => CommitColor();
                color.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitColor(); };
                panel.Children.Add(Row(Label("目标色"), swatch, color));
                break;
        }
        if (driver.Combine == DriverCombine.Select) {
            var text = new TextBox { Text = driver.TextValue, PlaceholderText = "触发时的文本", Width = 160 };
            text.TextChanging += (_, _) => Edit(d => d with { TextValue = text.Text ?? "" });
            panel.Children.Add(Row(Label("目标文本"), text));
        }
        if (source.Parameters.HasFlag(DriverSourceParams.Period))
            Number(panel, "周期 (秒)", driver.PeriodSeconds, DriverMath.MinPeriod, DriverMath.MaxPeriod, .5, (d, n) => d with { PeriodSeconds = n });
        if (source.Parameters.HasFlag(DriverSourceParams.Smoothing) && kind == DriverValueKind.Number)
            Number(panel, "平滑 (秒)", driver.Smoothing, 0, DriverMath.MaxSmoothing, .05, (d, n) => d with { Smoothing = n });
        if (source.Parameters.HasFlag(DriverSourceParams.Phase))
            Number(advanced, "相位 (°)", driver.PhaseOffset, 0, DriverMath.MaxPhase, 15, (d, n) => d with { PhaseOffset = n });
        if (advanced.Children.Count > 0)
            panel.Children.Add(new Expander { Header = "高级设置", Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        return panel;
    }
}
