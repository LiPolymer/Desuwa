using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Scene;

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
    readonly List<(int Index, TextBlock Output)> _outputs = [];
    static (DriverValueKind Kind, ValueDriver Driver)? _clipboard;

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
        window.Layers.Children.Add(Row(Label(index < 0 ? "添加来源" : "更换来源", true), ActionButton("返回", RefreshStack)));
        window.Layers.Children.Add(Picker(slot, index));
    }

    void RefreshStack() {
        if (_stack is not { } window || _stackSlot is not { } slot)
            return;
        window.Layers.Children.Clear();
        window.Footer.Children.Clear();
        _outputs.Clear();
        window.Paste.IsEnabled = CanPaste(slot);
        foreach (var index in Indices(slot)) {
            var driver = _model.Drivers[index];
            var enabled = new CheckBox { IsChecked = driver.Enabled, MinWidth = 24, Padding = new Thickness(0) };
            ToolTip.SetTip(enabled, "启用此层");
            enabled.IsCheckedChanged += (_, _) => _model.Drivers = _model.Drivers.SetItem(index, _model.Drivers[index] with { Enabled = enabled.IsChecked == true });
            var output = Label("");
            output.MaxWidth = 90;
            _outputs.Add((index, output));
            var name = ActionButton($"{(_expanded == index ? "⌄" : "›")}  {Describe(driver)}", () => {
                _expanded = _expanded == index ? -1 : index;
                RefreshStack();
            });
            var grip = Label("⠿", true);
            grip.Cursor = new Cursor(StandardCursorType.SizeAll);
            grip.Padding = new Thickness(4, 6);
            ToolTip.SetTip(grip, "拖动排序");
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), ColumnSpacing = 3 };
            var remove = ActionButton("×", () => Remove(index), "删除此层");
            foreach (var child in new Control[] { grip, enabled, name, output, remove }) {
                Grid.SetColumn(child, header.Children.Count);
                header.Children.Add(child);
            }
            var body = new StackPanel { Spacing = 5, Children = { header } };
            if (_expanded == index) {
                if (!Missing(driver))
                    body.Children.Add(Parameters(slot, index));
                else
                    body.Children.Add(Label("来源不可用，已跳过此层。"));
                body.Children.Add(Row(ActionButton("更换来源", () => ShowStackPicker(window, slot, index)),
                    ActionButton("复制", () => {
                        _clipboard = (slot.Kind, _model.Drivers[index]);
                        window.Paste.IsEnabled = CanPaste(slot);
                    }), ActionButton("↑", () => Move(slot, index, -1), "上移"), ActionButton("↓", () => Move(slot, index, 1), "下移")));
            }
            var card = new Border { Child = body, CornerRadius = new CornerRadius(7), Padding = new Thickness(7),
                BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(52, 128, 128, 128)) };
            window.Layers.Children.Add(card);
            grip.PointerPressed += (_, e) => {
                if (e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) {
                    e.Pointer.Capture(grip);
                    card.Opacity = .55;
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
        if (_outputs.Count == 0)
            window.Layers.Children.Add(Label("当前使用基础值，点「添加」选择来源。"));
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
            var output = showLayers ? _outputs[layer++].Output : null;
            var driver = _model.Drivers[index];
            if (!driver.Enabled || !_surface.TryGetDriverSample(_model, index, out var sample)) {
                if (output != null)
                    output.Text = driver.Enabled ? "—" : "停用";
                continue;
            }
            current = DriverMath.Apply(current, driver, sample);
            if (output != null)
                output.Text = slot.ReadBase == null ? sample.AsString() : "→ " + Display(slot, current);
        }
        return slot.Kind == DriverValueKind.Number && slot.Clamp
            ? DriverValue.FromNumber(Math.Clamp(current.AsNumber(), slot.Min, slot.Max)) : current;
    }

    void SampleStack(DriverStackWindow window, DriverSlot slot) {
        var basis = slot.ReadBase?.Invoke(_model);
        var result = EvaluateSlot(slot, basis ?? DriverValue.DefaultFor(slot.Kind), showLayers: true);
        if (basis is not { } start) {
            window.Output.Text = "来源采样";
            return;
        }
        if (slot.Kind == DriverValueKind.Number)
            window.Trace.Push(result.AsNumber());
        window.Output.Text = $"{Display(slot, start)}  →  {Display(slot, result)}";
    }

    void AddExtract(StackPanel panel, DriverSlot slot) {
        if (slot.ReadBase == null || _model is SceneVariable)
            return;
        bool shared = Indices(slot).All(i => !Missing(_model.Drivers[i]) &&
            _surface.Registry.FindDriverSource(_model.Drivers[i].SourceId)?.Scope == DriverSourceScope.Surface);
        var extract = ActionButton(HasLayers(slot) ? "提取为变量…" : "新建变量并绑定…", () => {
            panel.Children.Clear();
            var name = new TextBox { Text = $"{slot.Label} {_document.Variables.Count + 1}", PlaceholderText = "变量名", MinWidth = 100, MaxWidth = 156 };
            void Confirm() {
                if (!string.IsNullOrWhiteSpace(name.Text))
                    Extract(slot, name.Text.Trim());
            }
            name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Confirm(); };
            panel.Children.Add(Row(name, ActionButton("确定", Confirm), ActionButton("取消", Refresh)));
            name.Focus();
            name.SelectAll();
        });
        extract.IsEnabled = shared;
        if (!shared)
            ToolTip.SetTip(extract, "悬停等局部来源或缺失来源不能提取为场景变量");
        panel.Children.Add(extract);
    }

    void Extract(DriverSlot slot, string name) {
        var drivers = _model.Drivers;
        var variable = new SceneVariable {
            Name = name, Kind = slot.Kind, Value = slot.ReadBase!(_model), Unit = slot.Unit,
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
