using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    Control Parameters(DriverSlot slot, int index, bool inStack = false, Button? ungroup = null) {
        var driver = Layers(inStack)[index];
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(2, 0, 2, 2) };
        var child = InlineChild(driver);
        var descriptor = Descriptor(driver);
        if (child != null) AddParameters(child, descriptor!.Stacks[0]);
        AddParameters(driver, null);
        return panel;

        void AddParameters(ValueDriver owner, DriverStackSlot? inline) {
            if (Descriptor(owner) is not { } source) return;
            foreach (var p in source.Parameters) {
                if (p.Visible?.Invoke(owner) == false) continue;
                var value = owner.Parameter(p);
                var label = p.Label;
                void Set(DriverValue v, bool structural = false) {
                    var layers = Layers(inStack);
                    if (_disposed || index >= layers.Count || !ReferenceEquals(driver, layers[index])) return;
                    var current = inline == null ? driver : driver.Stack(inline.Id)[0];
                    if (v == current.Parameter(p) || !p.Accepts(v)) return;
                    var next = current with { Parameters = current.Parameters.SetItem(p.Id, v) };
                    driver = inline == null ? next : driver.WithStack(inline.Id, [next]);
                    if (ungroup != null) ungroup.IsEnabled = CanUngroup(driver, descriptor!.Stacks[0]);
                    _editingParameter = !structural;
                    try { SetLayers(layers.SetItem(index, driver), inStack); }
                    finally { _editingParameter = false; }
                    if (!structural && _flyout.IsOpen && _stack != null) {
                        if (inStack) ShowSlot(slot); else RefreshStack();
                    }
                }

                Control editor;
                if (p.Choices.Length > 0) {
                    var combo = new ComboBox {
                        ItemsSource = p.Choices.Select(c => c.Label).ToArray(),
                        SelectedIndex = p.Choices.Select(c => c.Id).ToList().IndexOf(value.AsString()), MinWidth = 0
                    };
                    combo.SelectionChanged += (_, _) => {
                        if (combo.SelectedIndex >= 0) Set(DriverValue.FromString(p.Choices[combo.SelectedIndex].Id), true);
                    };
                    editor = combo;
                } else switch (value.Kind) {
                    case DriverValueKind.Number: {
                        var native = slot.Kind == source.OutputKind && p.UseSlotUnits?.Invoke(owner) == true &&
                            inline?.InlineSlotUnits?.Invoke(driver) != false;
                        var scale = native ? slot.DisplayScale : p.DisplayScale;
                        double basis = 0, min = p.Min, max = p.Max;
                        if (child != null && inline == null && p.IsOffset?.Invoke(owner) == true &&
                            Descriptor(child)?.ActiveValueLabel is { } active && slot.ReadBase != null &&
                            (!inStack || _path.Count == 0) && Indices(slot).First() == index) {
                            label = active;
                            basis = slot.ReadBase(_model).AsNumber();
                            min = Math.Max(slot.Min, min + basis);
                            max = Math.Min(slot.Max, max + basis);
                        }
                        if (native && slot.Unit != "") label += $" ({slot.Unit})";
                        double n = basis + value.AsNumber();
                        var box = new NumericUpDown {
                            Minimum = (decimal)(Math.Min(n, min) * scale), Maximum = (decimal)(Math.Max(n, max) * scale),
                            Increment = (decimal)(native ? slot.SmallChange : p.Step * scale),
                            FormatString = native ? slot.Format : "0.###", Value = (decimal)(n * scale), MinWidth = 0
                        };
                        box.ValueChanged += (_, e) => {
                            if (e.NewValue is { } updated) Set(DriverValue.FromNumber((double)updated / scale - basis));
                        };
                        editor = box;
                        break;
                    }
                    case DriverValueKind.Bool: {
                        var toggle = new ToggleSwitch { IsChecked = value.AsBool() };
                        toggle.IsCheckedChanged += (_, _) => Set(DriverValue.FromBool(toggle.IsChecked == true), true);
                        editor = toggle;
                        break;
                    }
                    case DriverValueKind.Color: {
                        var picker = new ColorPicker { Color = value.AsColor(), IsAlphaEnabled = true, IsAlphaVisible = true, MinWidth = 0 };
                        var hex = new TextBox { Text = value.AsString(), FontFamily = new FontFamily("Consolas"), MinWidth = 0 };
                        picker.ColorChanged += (_, e) => {
                            hex.Text = DriverValue.FormatColor(e.NewColor);
                            Set(DriverValue.FromColor(e.NewColor));
                        };
                        void Commit() {
                            if (Color.TryParse(hex.Text, out var color)) picker.Color = color;
                            hex.Text = DriverValue.FormatColor(picker.Color);
                        }
                        hex.LostFocus += (_, _) => Commit();
                        hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
                        Grid.SetColumn(hex, 1);
                        editor = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*"), ColumnSpacing = 6, Children = { picker, hex } };
                        break;
                    }
                    default: {
                        var text = new TextBox { Text = value.AsString(), MinWidth = 0 };
                        text.TextChanging += (_, _) => Set(DriverValue.FromString(text.Text));
                        editor = text;
                        break;
                    }
                }
                editor.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(editor, 1);
                panel.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("88,*"), ColumnSpacing = 8,
                    Children = { Label(label, secondary: true), editor } });
            }
        }
    }
}
