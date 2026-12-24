using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

public static class FieldEditor {
    public static Control Create(ModelField p, DriverValue value, Action<DriverValue, bool> set,
        DriverSlot? units = null, IServiceProvider? services = null) =>
        Create(p, value, set, units, out _, services);

    internal static Control Create(ModelField p, DriverValue value, Action<DriverValue, bool> set, DriverSlot? units,
        out Action<DriverValue> refresh, IServiceProvider? services = null) {
        if (p.Editor != null) {
            var (editor, sync) = p.Editor(value, next => set(next, false), services);
            refresh = sync;
            return editor;
        }
        if (p.Choices.Length > 0) {
            var ids = p.Choices.Select(c => c.Id).ToList();
            var combo = new ComboBox {
                ItemsSource = p.Choices.Select(c => c.Label).ToArray(), SelectedIndex = ids.IndexOf(value.AsString()), MinWidth = 0
            };
            combo.SelectionChanged += (_, _) => {
                if (combo.SelectedIndex >= 0) set(DriverValue.FromString(ids[combo.SelectedIndex]), true);
            };
            refresh = v => combo.SelectedIndex = ids.IndexOf(v.AsString());
            return combo;
        }
        switch (value.Kind) {
            case DriverValueKind.Vector2:
            case DriverValueKind.Number: {
                var scale = units?.DisplayScale ?? p.DisplayScale;
                double step = units?.SmallChange ?? p.Step * scale;
                if (step <= 0 || !double.IsFinite(step)) step = .1;
                var format = units?.Format ?? "0.###";
                if (value.Kind == DriverValueKind.Vector2) {
                    var pair = new VectorField(p.Min, p.Max, step, scale, format: format) { Value = value.AsVector() };
                    pair.Edited += vector => set(DriverValue.FromVector(vector), false);
                    refresh = v => pair.Value = v.AsVector();
                    return pair;
                }
                double n = value.AsNumber(), low = Math.Min(n, p.Min) * scale, high = Math.Max(n, p.Max) * scale;
                var box = new ScrubNumber {
                    Minimum = low, Maximum = high, SmallChange = step,
                    LargeChange = units?.LargeChange ?? step * 10, DragStep = units?.DragStep ?? step,
                    Format = format, ShowFill = high > low && high - low <= 1000, Value = n * scale, MinWidth = 0
                };
                box.ValueChanged += (_, e) => set(DriverValue.FromNumber(e.NewValue / scale), false);
                refresh = v => box.Value = v.AsNumber() * scale;
                return box;
            }
            case DriverValueKind.Bool: {
                var toggle = new ToggleSwitch { IsChecked = value.AsBool() };
                toggle.IsCheckedChanged += (_, _) => set(DriverValue.FromBool(toggle.IsChecked == true), true);
                refresh = v => toggle.IsChecked = v.AsBool();
                return toggle;
            }
            case DriverValueKind.Color: {
                var picker = new ColorPicker { Color = value.AsColor(), IsAlphaEnabled = true, IsAlphaVisible = true, MinWidth = 0 };
                var formatted = value.AsString();
                var hex = new TextBox { Text = formatted, FontFamily = new FontFamily("Consolas"), MinWidth = 0 };
                picker.ColorChanged += (_, e) => {
                    hex.Text = formatted = DriverValue.FormatColor(e.NewColor);
                    set(DriverValue.FromColor(e.NewColor), false);
                };
                void Commit() {
                    if (Color.TryParse(hex.Text, out var color)) picker.Color = color;
                    hex.Text = formatted;
                }
                hex.LostFocus += (_, _) => Commit();
                hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
                Grid.SetColumn(hex, 1);
                refresh = v => {
                    if (picker.Color != v.AsColor()) picker.Color = v.AsColor();
                    else if (!hex.IsKeyboardFocusWithin && hex.Text != formatted) hex.Text = formatted;
                };
                return new Grid { ColumnDefinitions = new ColumnDefinitions("56,*"), ColumnSpacing = 6, Children = { picker, hex } };
            }
            default: {
                var text = new TextBox { Text = value.AsString(), MinWidth = 0 };
                text.TextChanging += (_, _) => set(DriverValue.FromString(text.Text), false);
                refresh = v => text.Text = v.AsString();
                return text;
            }
        }
    }
}
