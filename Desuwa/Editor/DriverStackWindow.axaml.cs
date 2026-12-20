using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

public partial class DriverStackWindow : Window {
    public DriverStackWindow() {
        InitializeComponent();
        Dismiss.Click += (_, _) => Close();
        KeyDown += (_, e) => {
            if (!e.Handled && e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }
}

internal sealed partial class DriverSlotButton {
    DriverStackWindow? _stack;
    DriverSlot? _stackSlot;
    int _expanded = -1;
    readonly List<(int Index, TextBlock Output, Border? Swatch)> _outputs = [];
    Border? _baseSwatch;
    Border? _resultSwatch;
    TextBlock? _baseColorText;
    TextBlock? _resultColorText;
    static (DriverValueKind Kind, ValueDriver Driver)? _clipboard;

    internal static Border CreateColorSwatch(double width, double height, double radius = 3) {
        var fill = new Border { CornerRadius = new CornerRadius(radius) };
        var tile = new DrawingGroup {
            Children = {
                new GeometryDrawing {
                    Brush = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
                    Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8))
                },
                new GeometryDrawing {
                    Brush = new SolidColorBrush(Color.FromRgb(185, 185, 185)),
                    Geometry = new RectangleGeometry(new Rect(0, 0, 4, 4))
                },
                new GeometryDrawing {
                    Brush = new SolidColorBrush(Color.FromRgb(185, 185, 185)),
                    Geometry = new RectangleGeometry(new Rect(4, 4, 4, 4))
                }
            }
        };
        var frame = new Border {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new DrawingBrush {
                Drawing = tile,
                TileMode = TileMode.Tile,
                DestinationRect = new RelativeRect(0, 0, 8, 8, RelativeUnit.Absolute)
            },
            Child = fill
        };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("ControlStrokeColorDefaultBrush"));
        return frame;
    }

    internal static void SetSwatchColor(Border swatch, Color color) {
        if (swatch.Child is Border fill) {
            if (fill.Background is SolidColorBrush brush)
                brush.Color = color;
            else
                fill.Background = new SolidColorBrush(color);
        }
    }

    void OpenStack(DriverSlot slot) {
        _flyout.Hide();
        if (_stack != null && _stackSlot == slot) {
            _stack.Activate();
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        _stack?.Close();
        var window = _stack = new DriverStackWindow();
        _stackSlot = slot;
        _expanded = Indices(slot).FirstOrDefault(-1);
        window.Target.Text = $"{slot.Label} · {DriverMath.KindLabel(slot.Kind)}";
        window.Trace.IsVisible = slot.Kind == DriverValueKind.Number && slot.ReadBase != null;
        if (slot.Kind == DriverValueKind.Color) {
            _baseSwatch = CreateColorSwatch(16, 16, 4);
            _resultSwatch = CreateColorSwatch(16, 16, 4);
            _baseColorText = new TextBlock { FontSize = 12, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center };
            _baseColorText.Bind(TextBlock.ForegroundProperty, _baseColorText.GetResourceObservable("TextFillColorSecondaryBrush"));
            _resultColorText = new TextBlock { FontSize = 12, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var arrow = MakeIcon(FluentGlyph.ChevronRight, 12, secondary: true);
            window.OutputHost.Content = new StackPanel {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _baseSwatch, _baseColorText, arrow, _resultSwatch, _resultColorText }
            };
        } else {
            _baseSwatch = _resultSwatch = null;
            _baseColorText = _resultColorText = null;
            window.OutputHost.Content = window.Output;
        }
        window.Add.Click += (_, _) => ShowStackPicker(window, slot);
        window.Paste.Click += (_, _) => {
            if (CanPaste(slot) && _clipboard is { } copied) {
                _expanded = _model.Drivers.Count;
                _model.Drivers = _model.Drivers.Add(copied.Driver with { Target = slot.Id });
            }
        };
        window.Activated += (_, _) => window.Paste.IsEnabled = CanPaste(slot);
        window.Pause.IsCheckedChanged += (_, _) => _surface.SetDriverBypass(_model, slot.Id, window.Pause.IsChecked == true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => SampleStack(window, slot);
        window.Closed += (_, _) => {
            timer.Stop();
            if (window.Pause.IsChecked == true)
                _surface.SetDriverBypass(_model, slot.Id, false);
            _outputs.Clear();
            _baseSwatch = _resultSwatch = null;
            _baseColorText = _resultColorText = null;
            _stack = null;
            _stackSlot = null;
        };
        RefreshStack();
        window.ShowBeside(owner is VariablesWindow && owner.Owner is Window tools ? tools : owner);
        timer.Start();
    }

    bool CanPaste(DriverSlot slot) {
        if (_clipboard is not { } copy || copy.Kind != slot.Kind)
            return false;
        if (copy.Driver.SourceId == DriverSources.Variable)
            return Variable(copy.Driver) is { } v && Compatible(slot, v);
        return _surface.Registry.FindDriverSource(copy.Driver.SourceId) is { } source &&
               (_allowHostSources || source.Scope == DriverSourceScope.Surface);
    }

    void ShowStackPicker(DriverStackWindow window, DriverSlot slot, int index = -1) {
        window.Layers.Children.Clear();
        window.Viewport.Offset = default;
        var title = Label(index < 0 ? "添加来源" : "更换来源", heading: true);
        window.Layers.Children.Add(Row(ToolIcon(FluentGlyph.ChevronLeft, RefreshStack, "返回"), title));
        var card = new Border { Padding = new Thickness(6), Child = Picker(slot, index) };
        card.Classes.Add("driverCard");
        window.Layers.Children.Add(card);
    }

    void RefreshStack() {
        if (_stack is not { } window || _stackSlot is not { } slot)
            return;
        window.Layers.Children.Clear();
        window.Footer.Children.Clear();
        _outputs.Clear();
        window.Paste.IsEnabled = CanPaste(slot);

        var indices = Indices(slot).ToList();
        for (int pos = 0; pos < indices.Count; pos++) {
            int index = indices[pos];
            var driver = _model.Drivers[index];
            bool expanded = _expanded == index;
            bool isFirst = pos == 0;
            bool isLast = pos == indices.Count - 1;

            var grip = new Border {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Padding = new Thickness(4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FluentIcon { Icon = FluentGlyph.ReOrderDotsVertical, FontSize = 15 }
            };
            ((FluentIcon)grip.Child).Classes.Add("dragGrip");
            ToolTip.SetTip(grip, "拖动排序");

            var enabled = new CheckBox {
                IsChecked = driver.Enabled,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(enabled, "启用此层");
            enabled.IsCheckedChanged += (_, _) =>
                _model.Drivers = _model.Drivers.SetItem(index, _model.Drivers[index] with { Enabled = enabled.IsChecked == true });

            var name = ActionRow(
                Missing(driver) ? FluentGlyph.Warning : SourceGlyph(driver.SourceId),
                Describe(driver),
                () => {
                    _expanded = expanded ? -1 : index;
                    RefreshStack();
                },
                trailingIcon: expanded ? FluentGlyph.ChevronDown : FluentGlyph.ChevronRight,
                secondary: !driver.Enabled);

            var output = Label("", secondary: true);
            output.FontSize = 11;
            output.FontFamily = new FontFamily("Consolas");
            output.MaxWidth = 86;
            Border? outputSwatch = null;
            Control outputHost = output;
            if (slot.Kind == DriverValueKind.Color) {
                outputSwatch = CreateColorSwatch(14, 14, 3);
                outputSwatch.IsVisible = false;
                outputHost = new StackPanel {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { outputSwatch, output }
                };
            }
            _outputs.Add((index, output, outputSwatch));

            var remove = ToolIcon(FluentGlyph.Dismiss, () => Remove(index), "删除此层");

            var header = new Grid {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
                ColumnSpacing = 4
            };
            Control[] headerControls = [grip, enabled, name, outputHost, remove];
            for (int c = 0; c < headerControls.Length; c++) {
                Grid.SetColumn(headerControls[c], c);
                header.Children.Add(headerControls[c]);
            }

            var body = new StackPanel { Spacing = 6, Children = { header } };
            if (expanded) {
                body.Children.Add(Divider());
                if (!Missing(driver)) {
                    body.Children.Add(Parameters(slot, index));
                } else {
                    var warn = Label("来源不可用，已跳过此层。", secondary: true);
                    warn.Margin = new Thickness(4, 2);
                    body.Children.Add(warn);
                }
                var swapBtn = ActionRow(FluentGlyph.ArrowSwap, "更换来源", () => ShowStackPicker(window, slot, index), secondary: true);
                var copyBtn = ToolIcon(FluentGlyph.Copy, () => {
                    _clipboard = (slot.Kind, _model.Drivers[index]);
                    window.Paste.IsEnabled = CanPaste(slot);
                }, "复制此层");
                var upBtn = ToolIcon(FluentGlyph.ArrowUp, () => Move(slot, index, -1), "上移");
                upBtn.IsEnabled = !isFirst;
                var downBtn = ToolIcon(FluentGlyph.ArrowDown, () => Move(slot, index, 1), "下移");
                downBtn.IsEnabled = !isLast;
                body.Children.Add(Divider());
                body.Children.Add(Row(swapBtn, copyBtn, upBtn, downBtn));
            }

            var card = new Border { Child = body, Padding = new Thickness(8, 6) };
            card.Classes.Add("driverCard");
            window.Layers.Children.Add(card);

            grip.PointerPressed += (_, e) => {
                if (e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) {
                    e.Pointer.Capture(grip);
                    card.Opacity = 0.55;
                    e.Handled = true;
                }
            };
            grip.PointerCaptureLost += (_, _) => card.Opacity = 1;
            grip.PointerReleased += (_, e) => {
                if (e.Pointer.Captured != grip)
                    return;
                e.Pointer.Capture(null);
                var y = e.GetPosition(window.Layers).Y;
                var target = window.Layers.Children.TakeWhile(c => c.Bounds.Bottom < y).Count();
                Move(slot, index, Math.Min(target, _outputs.Count - 1) - _outputs.FindIndex(x => x.Index == index));
            };
        }

        if (_outputs.Count == 0) {
            var empty = Label("当前使用基础值，点击右上角「添加」选择来源。", secondary: true);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 24, 0, 0);
            window.Layers.Children.Add(empty);
        }

        AddExtract(window.Footer, slot);
        SampleStack(window, slot);
    }

    void Move(DriverSlot slot, int index, int delta) {
        var indices = Indices(slot).ToList();
        var from = indices.IndexOf(index);
        var to = from + delta;
        if (delta == 0 || to < 0 || to >= indices.Count)
            return;
        var drivers = _model.Drivers.ToBuilder();
        var moving = drivers[index];
        for (int i = from; i != to; i += Math.Sign(delta))
            drivers[indices[i]] = drivers[indices[i + Math.Sign(delta)]];
        _expanded = indices[to];
        drivers[_expanded] = moving;
        _model.Drivers = drivers.ToImmutable();
    }

    static string Display(DriverSlot slot, DriverValue value) => value.Kind switch {
        DriverValueKind.Number => (value.AsNumber() * slot.DisplayScale).ToString(slot.Format) + slot.Unit,
        DriverValueKind.Bool => value.AsBool() ? "开" : "关",
        _ => value.AsString()
    };

    DriverValue EvaluateSlot(DriverSlot slot, DriverValue basis, bool showLayers = false) {
        var current = basis;
        int layer = 0;
        foreach (var index in Indices(slot)) {
            var entry = showLayers ? _outputs[layer++] : default;
            var output = showLayers ? entry.Output : null;
            var swatch = showLayers ? entry.Swatch : null;
            var driver = _model.Drivers[index];
            if (!driver.Enabled || !_surface.TryGetDriverSample(_model, index, out var sample)) {
                if (output != null)
                    output.Text = driver.Enabled ? "—" : "停用";
                if (swatch != null)
                    swatch.IsVisible = false;
                continue;
            }
            current = DriverMath.Apply(current, driver, sample);
            if (output != null)
                output.Text = slot.ReadBase == null ? sample.AsString() : (slot.Kind == DriverValueKind.Color ? current.AsString() : $"→ {Display(slot, current)}");
            if (swatch != null && current.Kind == DriverValueKind.Color) {
                SetSwatchColor(swatch, current.AsColor());
                swatch.IsVisible = true;
            }
        }
        return slot.Kind == DriverValueKind.Number && slot.Clamp
            ? DriverValue.FromNumber(Math.Clamp(current.AsNumber(), slot.Min, slot.Max))
            : current;
    }

    void SampleStack(DriverStackWindow window, DriverSlot slot) {
        var basis = slot.ReadBase?.Invoke(_model);
        var result = EvaluateSlot(slot, basis ?? DriverValue.DefaultFor(slot.Kind), showLayers: true);
        if (basis is not { } start) {
            window.Output.Text = "来源采样";
            return;
        }
        if (slot.Kind == DriverValueKind.Color && _baseSwatch != null && _resultSwatch != null) {
            SetSwatchColor(_baseSwatch, start.AsColor());
            SetSwatchColor(_resultSwatch, result.AsColor());
            if (_baseColorText != null)
                _baseColorText.Text = start.AsString();
            if (_resultColorText != null)
                _resultColorText.Text = result.AsString();
            return;
        }
        if (slot.Kind == DriverValueKind.Number)
            window.Trace.Push(result.AsNumber());
        window.Output.Text = $"{Display(slot, start)}  →  {Display(slot, result)}";
    }

    void AddExtract(Panel panel, DriverSlot slot) {
        if (slot.ReadBase == null || _model is SceneVariable)
            return;
        bool shared = Indices(slot).All(i => !Missing(_model.Drivers[i]) &&
            _surface.Registry.FindDriverSource(_model.Drivers[i].SourceId)?.Scope == DriverSourceScope.Surface);
        var extract = ActionRow(
            FluentGlyph.ArrowExport,
            HasLayers(slot) ? "提取为变量…" : "新建变量并绑定…",
            () => {
                panel.Children.Clear();
                var name = new TextBox {
                    Text = $"{slot.Label} {_document.Variables.Count + 1}",
                    PlaceholderText = "变量名",
                    MinWidth = 100,
                    MaxWidth = 160,
                    VerticalAlignment = VerticalAlignment.Center
                };
                void Confirm() {
                    if (!string.IsNullOrWhiteSpace(name.Text))
                        Extract(slot, name.Text.Trim());
                }
                name.KeyDown += (_, e) => {
                    if (e.Key == Key.Enter)
                        Confirm();
                };
                panel.Children.Add(Row(name,
                    ToolIcon(FluentGlyph.CheckboxChecked, Confirm, "确定"),
                    ToolIcon(FluentGlyph.Dismiss, Refresh, "取消")));
                name.Focus();
                name.SelectAll();
            },
            secondary: true);
        extract.IsEnabled = shared;
        if (!shared)
            ToolTip.SetTip(extract, "悬停等局部来源或缺失来源不能提取为场景变量");
        panel.Children.Add(extract);
    }

    void Extract(DriverSlot slot, string name) {
        var drivers = _model.Drivers;
        var variable = new SceneVariable {
            Name = name,
            Kind = slot.Kind,
            Value = slot.ReadBase!(_model),
            Unit = slot.Unit,
            DisplayScale = slot.DisplayScale,
            Clamp = slot.Clamp && double.IsFinite(slot.Min) && double.IsFinite(slot.Max),
            Min = double.IsFinite(slot.Min) ? slot.Min : Math.Min(-100, slot.Max),
            Max = double.IsFinite(slot.Max) ? slot.Max : Math.Max(100, slot.Min),
            Drivers = drivers.Where(d => d.Target == slot.Id).Select(d => d with { Target = SceneVariable.ValueTarget }).ToImmutableList()
        };
        _document.Variables.Add(variable);
        BindVariable(slot, variable, true);
    }
}
