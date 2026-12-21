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

    void OpenStack(DriverSlot slot, Guid? focus = null) {
        _flyout.Hide();
        void FocusLayer() {
            _path.Clear();
            _expanded = focus.HasValue ? _model.Drivers.FindIndex(d => d.Id == focus) : Indices(slot).FirstOrDefault(-1);
            if (focus.HasValue && _expanded >= 0 && Descriptor(_model.Drivers[_expanded])?.Stacks is { Length: 1 } stacks) {
                _path.Add((focus.Value, stacks[0]));
                _expanded = 0;
            }
        }
        if (_stack != null && _stackSlot == slot) {
            FocusLayer();
            RefreshStack();
            _stack.Activate();
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        _stack?.Close();
        var window = _stack = new DriverStackWindow();
        _stackSlot = slot;
        FocusLayer();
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
        window.Wrap.Click += (_, _) => SelectRange(slot);
        window.Paste.Click += (_, _) => {
            if (CanPaste(slot) && _clipboard is { } copied) {
                var layers = Layers(true);
                _expanded = layers.Count;
                SetLayers(layers.Add(DriverTree.Copy(copied.Driver, slot.Id)), true);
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
            _path.Clear();
        };
        RefreshStack();
        window.ShowBeside(owner is VariablesWindow && owner.Owner is Window tools ? tools : owner);
        timer.Start();
    }

    bool CanPaste(DriverSlot slot) {
        if (_clipboard is not { } copy || copy.Kind != (CurrentStack?.OutputKind ?? slot.Kind) ||
            !Room(Layers(true).Count + 1))
            return false;
        if (_path.Count + Depth(copy.Driver) > DriverTree.MaxDepth ||
            DriverTree.Walk(_model.Drivers).Count() + DriverTree.Walk([copy.Driver]).Count() > DriverTree.MaxNodes)
            return false;
        return DriverTree.Walk([copy.Driver]).All(d => !Missing(d) &&
            (_allowHostSources || _surface.Registry.FindDriverSource(d.SourceId)?.Scope != DriverSourceScope.Host) &&
            (d.SourceId != DriverSources.Variable || _model is not SceneVariable self ||
             d.VariableId is { } id && !_surface.WouldCreateVariableCycle(self.Id, id)));
    }

    void ShowStackPicker(DriverStackWindow window, DriverSlot slot, int index = -1, bool insert = false) {
        window.Layers.Children.Clear();
        window.Viewport.Offset = default;
        var title = Label(insert ? "在此层之前插入" : index < 0 ? "添加操作" : "更换操作", heading: true);
        window.Layers.Children.Add(Row(ToolIcon(FluentGlyph.ChevronLeft, RefreshStack, "返回"), title));
        var card = new Border { Padding = new Thickness(6), Child = Picker(slot, index, inStack: true, insert) };
        card.Classes.Add("driverCard");
        window.Layers.Children.Add(card);
    }

    void RefreshStack() {
        if (_stack is not { } window || _stackSlot is not { } slot)
            return;
        window.Layers.Children.Clear();
        window.Footer.Children.Clear();
        _outputs.Clear();
        var layers = Layers(true);
        window.Paste.IsEnabled = CanPaste(slot);
        window.Target.Text = CurrentStack is { } currentStack
            ? $"{slot.Label} › {currentStack.Label} · {DriverMath.KindLabel(currentStack.OutputKind)}"
            : $"{slot.Label} · {DriverMath.KindLabel(slot.Kind)}";
        window.Add.IsEnabled = Room(layers.Count + 1) && _path.Count < DriverTree.MaxDepth;
        window.Wrap.IsVisible = Available.Any(d => d.Stacks.Any(s => s.AllowRangeWrapping));
        window.Wrap.IsEnabled = HasLayers(slot) && layers.Count > 0 && _path.Count + 1 < DriverTree.MaxDepth &&
            DriverTree.Walk(_model.Drivers).Count() < DriverTree.MaxNodes;
        if (_path.Count != 0)
            window.Footer.Children.Add(ActionRow(FluentGlyph.ChevronLeft, "返回上一级", Up));
        var indices = Indices(slot, true).ToList();
        for (int pos = 0; pos < indices.Count; pos++) {
            int index = indices[pos];
            var driver = layers[index];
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
            enabled.IsCheckedChanged += (_, _) => {
                var current = Layers(true);
                SetLayers(current.SetItem(index, current[index] with { Enabled = enabled.IsChecked == true }), true);
            };

            var name = ActionRow(
                Missing(driver) ? FluentGlyph.Warning : SourceGlyph((InlineChild(driver) ?? driver).SourceId),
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
            if (OutputOf(driver) == DriverValueKind.Color) {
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

            var remove = ToolIcon(FluentGlyph.Dismiss, () => SetLayers(Layers(true).RemoveAt(index), true), "删除此层");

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
                var ungroup = StackControls(body, index, driver);
                if (Descriptor(driver) != null || !Missing(driver)) {
                    body.Children.Add(Parameters(slot, index, inStack: true, ungroup));
                } else {
                    var warn = Label("来源不可用，已跳过此层。", secondary: true);
                    warn.Margin = new Thickness(4, 2);
                    body.Children.Add(warn);
                }
                var action = ActionRow(FluentGlyph.ArrowSwap, "更换操作", () => ShowStackPicker(window, slot, index), secondary: true);
                var insert = ToolIcon(FluentGlyph.Add, () => ShowStackPicker(window, slot, index, true), "在此层之前插入");
                insert.IsEnabled = window.Add.IsEnabled;
                var copyBtn = ToolIcon(FluentGlyph.Copy, () => {
                    _clipboard = (CurrentStack?.OutputKind ?? slot.Kind, Layers(true)[index]);
                    window.Paste.IsEnabled = CanPaste(slot);
                }, "复制此层");
                var upBtn = ToolIcon(FluentGlyph.ArrowUp, () => Move(slot, index, -1), "上移");
                upBtn.IsEnabled = !isFirst;
                var downBtn = ToolIcon(FluentGlyph.ArrowDown, () => Move(slot, index, 1), "下移");
                downBtn.IsEnabled = !isLast;
                body.Children.Add(Divider());
                body.Children.Add(Row(action, insert, copyBtn, upBtn, downBtn));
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

        if (_path.Count == 0)
            AddExtract(window.Footer, slot);
        SampleStack(window, slot);
    }

    void Move(DriverSlot slot, int index, int delta) {
        var indices = Indices(slot, true).ToList();
        var from = indices.IndexOf(index);
        var to = from + delta;
        if (delta == 0 || to < 0 || to >= indices.Count)
            return;
        var drivers = Layers(true).ToBuilder();
        var moving = drivers[index];
        for (int i = from; i != to; i += Math.Sign(delta))
            drivers[indices[i]] = drivers[indices[i + Math.Sign(delta)]];
        _expanded = indices[to];
        drivers[_expanded] = moving;
        SetLayers(drivers.ToImmutable(), true);
    }

    static string Display(DriverSlot slot, DriverValue value) => value.Kind switch {
        DriverValueKind.Number when slot.Kind == value.Kind => (value.AsNumber() * slot.DisplayScale).ToString(slot.Format) + slot.Unit,
        DriverValueKind.Bool => value.AsBool() ? "开" : "关",
        _ => value.AsString()
    };

    DriverValue EvaluateSlot(DriverSlot slot, DriverValue basis, bool showLayers = false) {
        var current = basis;
        var layers = Layers(showLayers);
        int layer = 0;
        foreach (var index in Indices(slot, showLayers)) {
            var entry = showLayers ? _outputs[layer++] : default;
            var output = showLayers ? entry.Output : null;
            var swatch = showLayers ? entry.Swatch : null;
            var driver = layers[index];
            if (!driver.Enabled || !_surface.TryGetDriverResult(_model, driver.Id, out var sample)) {
                if (output != null)
                    output.Text = driver.Enabled ? "—" : "停用";
                if (swatch != null)
                    swatch.IsVisible = false;
                continue;
            }
            current = sample.Output;
            if (output != null) {
                output.Text = sample.Issue ?? (current.Kind == DriverValueKind.Color ? current.AsString() : $"→ {Display(slot, current)}");
                ToolTip.SetTip(output, sample.Issue);
            }
            if (swatch != null && current.Kind == DriverValueKind.Color) {
                SetSwatchColor(swatch, current.AsColor());
                swatch.IsVisible = true;
            }
        }
        return (!showLayers || _path.Count == 0) && slot.Kind == DriverValueKind.Number && slot.Clamp
            ? DriverValue.FromNumber(Math.Clamp(current.AsNumber(), slot.Min, slot.Max))
            : current;
    }

    void SampleStack(DriverStackWindow window, DriverSlot slot) {
        var basis = slot.ReadBase?.Invoke(_model);
        if (CurrentStack is { } child) {
            basis = _surface.TryGetDriverResult(_model, _path[^1].Id, out var parent) && parent.Input.Kind == child.InputKind
                ? parent.Input : DriverValue.DefaultFor(child.InputKind);
            foreach (var item in Layers(true))
                if (_surface.TryGetDriverResult(_model, item.Id, out var sample)) {
                    basis = sample.Input;
                    break;
                }
        }
        var result = EvaluateSlot(slot, basis ?? DriverValue.DefaultFor(slot.Kind), showLayers: true);
        if (basis is not { } start) {
            window.Output.Text = "来源采样";
            return;
        }
        if (slot.Kind == DriverValueKind.Color && _baseSwatch != null && _resultSwatch != null) {
            _baseSwatch.IsVisible = start.Kind == DriverValueKind.Color;
            _resultSwatch.IsVisible = result.Kind == DriverValueKind.Color;
            SetSwatchColor(_baseSwatch, start.AsColor());
            SetSwatchColor(_resultSwatch, result.AsColor());
            if (_baseColorText != null)
                _baseColorText.Text = start.AsString();
            if (_resultColorText != null)
                _resultColorText.Text = result.AsString();
            return;
        }
        window.Trace.IsVisible = result.Kind == DriverValueKind.Number && slot.ReadBase != null;
        if (window.Trace.IsVisible)
            window.Trace.Push(result.AsNumber());
        window.Output.Text = $"{Display(slot, start)}  →  {Display(slot, result)}";
    }

    void AddExtract(Panel panel, DriverSlot slot) {
        if (slot.ReadBase == null || _model is SceneVariable)
            return;
        bool shared = DriverTree.Walk(_model.Drivers.Where(d => d.Target == slot.Id)).All(d => !Missing(d) &&
            _surface.Registry.FindDriverSource(d.SourceId)?.Scope != DriverSourceScope.Host);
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
            Drivers = drivers.Where(d => d.Target == slot.Id).Select(d => DriverTree.Copy(d, SceneVariable.ValueTarget)).ToImmutableList()
        };
        _document.Variables.Add(variable);
        BindVariable(slot, variable, true);
    }
}
