using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    Control Parameters(DriverSlot slot, int index, Branch branch, DriverParameter? only = null) {
        var driver = Layers(branch)[index];
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(2, 0, 2, 2) };
        if (Descriptor(driver) is { } source) {
            foreach (var p in source.Parameters) {
                if (only == null ? p.Visible?.Invoke(driver) == false : p != only) continue;
                var value = driver.Parameter(p);
                var label = p.Label;
                void Set(DriverValue v, bool structural = false) {
                    if (_disposed || !_locations.ContainsKey(driver.Id)) return;
                    var layers = Layers(branch);
                    if (index >= layers.Count || !ReferenceEquals(driver, layers[index])) return;
                    if (v == driver.Parameter(p) || !p.Accepts(v)) return;
                    driver = driver with { Parameters = driver.Parameters.SetItem(p.Id, v) };
                    _editingParameter = !structural;
                    try { SetLayers(layers.SetItem(index, driver), branch); }
                    finally { _editingParameter = false; }
                    if (!structural) UpdateRowSummary(driver);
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
                    case DriverValueKind.Vector2:
                    case DriverValueKind.Number: {
                        var native = slot.Kind == source.Signature(driver).Output && p.UseSlotUnits?.Invoke(driver) == true;
                        for (var path = branch; native && path.Key != null; path = _locations[path.Owner].Parent)
                            if (ParamOf(path) is { } operand && operand.UseSlotUnits?.Invoke(At(path.Owner)) != true)
                                native = false;
                        var scale = native ? slot.DisplayScale : p.DisplayScale;
                        double min = p.Min, max = p.Max;
                        double step = native ? slot.SmallChange : p.Step * scale;
                        if (step <= 0 || !double.IsFinite(step)) step = 0.1;
                        var format = native ? slot.Format : "0.###";
                        if (native && slot.Unit != "") label += $" ({slot.Unit})";
                        if (value.Kind == DriverValueKind.Vector2) {
                            var pair = new VectorField(min, max, step, scale, format: format) {
                                Value = value.AsVector()
                            };
                            pair.Edited += vector => Set(DriverValue.FromVector(vector));
                            editor = pair;
                            break;
                        }
                        double n = value.AsNumber();
                        double low = Math.Min(n, min) * scale;
                        double high = Math.Max(n, max) * scale;
                        bool finiteRange = double.IsFinite(low) && double.IsFinite(high) && high > low;
                        var box = new ScrubNumber {
                            Minimum = low, Maximum = high,
                            SmallChange = step, LargeChange = step * 10, DragStep = step,
                            Format = format, ShowFill = finiteRange && high - low <= 1000,
                            Value = n * scale, MinWidth = 0
                        };
                        box.ValueChanged += (_, e) => Set(DriverValue.FromNumber(e.NewValue / scale));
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
                if (p.Drivable && only == null) {
                    var address = new Branch(driver.Id, p.StackId);
                    var stack = driver.Stack(p.StackId);
                    var bound = stack.Count != 0;
                    var missing = bound && stack.Any(Missing);
                    var drive = new Button {
                        Content = MakeIcon(missing ? FluentGlyph.Warning : bound ? FluentGlyph.Layer : FluentGlyph.MathFormula, 14),
                        Width = 28, Height = 32, MinWidth = 0, MinHeight = 0
                    };
                    drive.Classes.Add("driverSlot");
                    drive.Classes.Set("active", bound && !missing);
                    drive.Classes.Set("missing", missing);
                    drive.IsEnabled = bound || Nesting(address) < DriverTree.MaxDepth;
                    var tip = bound ? $"编辑{label}驱动" : $"驱动{label}";
                    ToolTip.SetTip(drive, tip);
                    Avalonia.Automation.AutomationProperties.SetName(drive, tip);
                    drive.Click += (_, _) => {
                        if (_stack == null || !_locations.ContainsKey(driver.Id)) return;
                        Reveal(address);
                        if (bound) SelectBranch(address);
                        else ShowStackPicker(address);
                    };
                    ListenForBranchDrop(drive, address, drive);
                    editor = Row(editor, drive);
                }
                editor.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(editor, 1);
                panel.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("88,*"), ColumnSpacing = 8,
                    Children = { Label(label, secondary: true), editor } });
            }
        }
        return panel;
    }
}
