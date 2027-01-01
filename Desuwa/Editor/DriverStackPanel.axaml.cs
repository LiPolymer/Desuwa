using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

public partial class DriverStackPanel : UserControl, IToolAnchorProvider, IDisposable {
    internal Action? Unmount { get; set; }

    public DriverStackPanel() => InitializeComponent();

    public Control? FindAnchor(string key) => key switch {
        "layers" => Viewport,
        "add" => Add,
        "output" => OutputHost,
        "inspector" => InspectorScroll,
        _ => null
    };

    public void Dispose() {
        var release = Unmount;
        Unmount = null;
        release?.Invoke();
    }
}

public class DriverStackWindow : FloatingToolWindow {
    internal DriverStackPanel Panel { get; } = new();
    internal Func<bool>? EscapeHandler { get; set; }

    protected override void OnEscape() {
        if (EscapeHandler?.Invoke() != true) base.OnEscape();
    }

    public DriverStackWindow() {
        Heading = "驱动器";
        Width = 438;
        Height = 656;
        MinWidth = 380;
        MinHeight = 480;
        var detail = Panel.Header.Child;
        Panel.Header.Child = null;
        Panel.Header.IsVisible = false;
        HeaderDetail = detail;
        Body = Panel;
        Closed += (_, _) => Panel.Dispose();
    }
}

internal sealed partial class DriverSlotButton {
    DriverStackPanel? _stack;
    DriverStackWindow? _desktop;
    DriverSlot? _openingSlot;
    bool Embedded => (_stack != null && _desktop == null) || TopLevel.GetTopLevel(this) is IEmbeddedToolHost;
    DriverSlot? _stackSlot;
    readonly List<(Guid Id, TextBlock Output, string? BranchKey, ModelField? Units)> _outputs = [];
    Border? _baseSwatch;
    Border? _resultSwatch;
    TextBlock? _baseColorText;
    TextBlock? _resultColorText;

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

    public bool MatchesTool(IDrivable model, string? fieldId) =>
        !_disposed && ReferenceEquals(_model, model) && _slots.Any(slot => slot.Id == fieldId);

    public IDisposable MountTool(Action<Control> present, string? fieldId = null) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = fieldId != null ? _slots.Single(s => s.Id == fieldId) : _openingSlot ?? _slots.Single();
        _flyout.Hide();
        CloseStack();
        return MountStack(new DriverStackPanel(), slot, null, present);
    }

    void CloseStack() {
        if (_desktop != null) _desktop.Close();
        else _stack?.Dispose();
    }

    void FocusLayer(DriverSlot slot, Guid? focus) {
        _focus = default;
        SelectOnly(focus ?? _model.Drivers.Get(slot.Id).FirstOrDefault()?.Id ?? Guid.Empty);
        if (focus.HasValue) _expanded.Add(focus.Value);
    }

    void OpenStack(DriverSlot slot, Guid? focus = null) {
        _flyout.Hide();
        if (_disposed) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is IEmbeddedToolHost host) {
            _openingSlot = slot;
            try {
                if (!host.TryOpenTool(this)) return;
            } finally {
                _openingSlot = null;
            }
        }
        if (_stack != null && _stackSlot == slot) {
            if (focus.HasValue) {
                FocusLayer(slot, focus);
                RefreshStack();
            }
            _desktop?.Activate();
            return;
        }
        if (top is IEmbeddedToolHost || top is not Window owner) return;
        CloseStack();
        var desktop = _desktop = new DriverStackWindow { EscapeHandler = HandleEscape };
        desktop.Activated += (_, _) => desktop.Panel.Paste.IsEnabled = CanPaste(Destination);
        MountStack(desktop.Panel, slot, focus, _ =>
            desktop.ShowBeside(owner is VariablesWindow && owner.Owner is Window tools ? tools : owner));
    }

    DriverStackPanel MountStack(DriverStackPanel window, DriverSlot slot, Guid? focus, Action<Control> present) {
        _stack = window;
        _stackSlot = slot;
        FocusLayer(slot, focus);
        window.TargetKind.Content = Pill(DriverMath.KindLabel(slot.Kind));
        window.Trace.IsVisible = slot.Kind is DriverValueKind.Number or DriverValueKind.Vector2 && slot.ReadBase != null;
        if (slot.Kind == DriverValueKind.Vector2) {
            window.Trace.Height = 64;
            window.Output.FontSize = 13;
        }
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
        window.Add.Click += (_, _) => ShowStackPicker(Destination);
        window.Paste.Click += (_, _) => Paste(Destination);
        window.KeyDown += OnTreeKey;
        ListenForTargetDrop(window.Viewport, () => _focus);
        window.Pause.IsCheckedChanged += (_, _) => _surface.SetDriverBypass(_model, slot.Id, window.Pause.IsChecked == true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => SampleStack(window, slot);
        window.Unmount = () => {
            timer.Stop();
            _cancelDrag?.Invoke();
            _desktop = null;
            _stack = null;
            _stackSlot = null;
            UnmountInspector();
            if (window.Pause.IsChecked == true)
                _surface.SetDriverBypass(_model, slot.Id, false);
            _outputs.Clear();
            _baseSwatch = _resultSwatch = null;
            _baseColorText = _resultColorText = null;
            _locations.Clear();
            _previousPreviews.Clear();
            _summaries.Clear();
            _overridden.Clear();
            _expanded.Clear();
            _collapsed.Clear();
            _rows.Clear();
            _focus = default;
            _cancelDrag = null;
            _cancelRename = null;
            _inTransientInspector = false;
            _issueNodes.Clear();
            _issueBranches.Clear();
            SelectOnly(Guid.Empty);
        };
        try {
            RefreshStack();
            timer.Start();
            present(window);
            return window;
        } catch {
            window.Dispose();
            throw;
        }
    }

    Branch Destination => _selectedBranch ?? (_selection.Count == 1 && _locations.TryGetValue(_anchor, out var loc) &&
        _selection.Contains(_anchor) ? loc.Parent : _focus);

    void ShowStackPicker(Branch branch, int index = -1, bool insert = false) {
        var window = _stack!;
        var panel = window.Inspector;
        UnmountInspector();
        panel.Children.Clear();
        _inTransientInspector = true;
        window.InspectorScroll.Offset = default;
        string title = insert ? "在此层前插入" : index < 0 ? $"添加到 {BranchLabel(branch)}" : "更换操作";
        panel.Children.Add(Row(ActionRow(FluentGlyph.ChevronLeft, title, RefreshStack), Pill(DriverMath.KindLabel(StartKind(_stackSlot!, branch)))));
        panel.Children.Add(Picker(_stackSlot!, index, true, branch, insert));
    }

    void RefreshStack() {
        if (_stack is not { } window || _stackSlot is not { } slot) return;
        _cancelDrag?.Invoke();
        _cancelRename = null;
        _inTransientInspector = false;
        IndexTree(slot);
        window.Target.Text = TypeMismatch(slot)
            ? $"{slot.Label} · 类型不匹配" : slot.Label;
        window.Layers.Children.Clear();
        window.DropOverlay.Clear();
        window.DragStatus.IsVisible = false;
        window.VariableTarget.Clear();
        window.Footer.Children.Clear();
        if (_customDriver != null && (_selection.Count != 1 || !_selection.Contains(_customDriver.Id) ||
            At(_customDriver.Id) != _customDriver)) UnmountInspector();
        var inspector = window.Inspector.Children;
        if (_customSection == null) inspector.Clear();
        else {
            for (int i = inspector.Count - 1; i >= 0; i--)
                if (inspector[i] != _customSection.Panel) inspector.RemoveAt(i);
        }
        window.Breadcrumbs.Children.Clear();
        _outputs.Clear();
        _rows.Clear();
        foreach (var (id, control) in _summaries)
            if (control is DriverRowPreview or DriverSparkline && control.Parent is Grid grid) {
                grid.Children.Remove(control);
                _previousPreviews[id] = control;
            }
        _summaries.Clear();
        FindOverrides();
        FindIssues(slot);
        RenderTree(window);
        _previousPreviews.Clear();
        window.Paste.IsEnabled = CanPaste(Destination);
        window.Add.IsEnabled = Room(Destination, Layers(Destination).Count + 1) && Nesting(Destination) < DriverTree.MaxDepth;
        if (_focus == default) AddExtract(window.Footer, slot);
        else window.Footer.Children.Add(ActionRow(FluentGlyph.ChevronLeft, "返回上一级", () => FocusBranch(_locations[_focus.Owner].Parent)));
        RenderInspector(window, slot);
        SampleStack(window, slot);
    }

    static string Display(DriverSlot slot, DriverValue value) => value.Kind switch {
        DriverValueKind.Number when slot.Kind == value.Kind => (value.AsNumber() * slot.DisplayScale).ToString(slot.Format) + slot.Unit,
        DriverValueKind.Vector2 when slot.Kind == value.Kind => value.FormatVector(slot.DisplayScale, slot.Format) + slot.Unit,
        DriverValueKind.Bool => value.AsBool() ? "开" : "关",
        _ => value.AsString()
    };

    DriverValue EvaluateSlot(DriverSlot slot, DriverValue basis) {
        var current = basis;
        foreach (var d in _model.Drivers.Get(slot.Id))
            if (d.IsEnabled && _surface.TryGetDriverResult(_model, d.Id, out var sample))
                current = sample.Output;
        if (current.Kind != slot.Kind) return basis;
        return slot.Clamp ? current.Clamp(slot.Min, slot.Max) : current;
    }

    void SampleStack(DriverStackPanel window, DriverSlot slot) {
        foreach (var (id, output, branchKey, units) in _outputs) {
            string Format(DriverValue value) => units == null ? Display(slot, value) : value.Kind switch {
                DriverValueKind.Number => (value.AsNumber() * units.DisplayScale).ToString("0.###"),
                DriverValueKind.Vector2 => value.FormatVector(units.DisplayScale, "0.###"),
                DriverValueKind.Bool => value.AsBool() ? "开" : "关",
                _ => value.AsString()
            };
            var d = At(id);
            if (branchKey != null) {
                output.Text = _surface.TryGetBranchResult(_model, id, branchKey, out var child)
                    ? child.Issue ?? $"{Format(child.Input)} → {Format(child.Output)}" : "未使用";
                ToolTip.SetTip(output, output.Text);
                continue;
            }
            DriverValue? value = null;
            if (d.IsEnabled && _surface.TryGetDriverResult(_model, id, out var sample)) {
                output.Text = sample.Issue ?? $"→ {Format(sample.Output)}";
                ToolTip.SetTip(output, sample.Issue ?? output.Text);
                if (sample.Issue == null) value = sample.Output;
            } else {
                output.Text = d.IsEnabled ? "—" : "停用";
                ToolTip.SetTip(output, null);
            }
            switch (_summaries.GetValueOrDefault(id)) {
                case DriverRowPreview preview: preview.Sample(d, value); break;
                case DriverSparkline trace:
                    if (trace.IsVisible && value is { } point) trace.Push(point);
                    else trace.Clear();
                    break;
            }
        }
        if (slot.Active?.Invoke(_model) == false) {
            if (_baseSwatch != null && _resultSwatch != null && _baseColorText != null && _resultColorText != null) {
                _baseSwatch.IsVisible = _resultSwatch.IsVisible = false;
                _baseColorText.Text = "当前条件不满足";
                _resultColorText.Text = "驱动未生效";
            } else {
                window.Trace.Clear();
                window.Output.Text = "当前条件不满足，驱动未生效";
            }
            return;
        }
        var basis = slot.ReadBase?.Invoke(_model);
        var result = EvaluateSlot(slot, basis ?? DriverValue.DefaultFor(slot.Kind));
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
        if (window.Trace.IsVisible) window.Trace.Push(result);
        window.Output.Text = $"{Display(slot, start)}  →  {Display(slot, result)}";
    }

    bool CanExtract(DriverSlot slot) =>
        (HasLayers(slot) || NodeCount < DriverTree.MaxNodes) &&
        DriverTree.Walk(_model.Drivers.Get(slot.Id)).All(d => d is VariableDriver
            ? Variable(d) != null : Descriptor(d) is { Scope: not DriverSourceScope.Host });

    void BeginExtract(Panel panel, DriverSlot slot) {
        panel.Children.Clear();
        var name = new TextBox {
            Text = $"{slot.Label} {_variables.Count + 1}", PlaceholderText = "变量名",
            MinWidth = 90, MaxWidth = 148, VerticalAlignment = VerticalAlignment.Center
        };
        void Confirm() {
            if (!string.IsNullOrWhiteSpace(name.Text)) Extract(slot, name.Text.Trim());
        }
        void Cancel() {
            if (_stack != null) RefreshStack();
            else ShowPicker(slot);
        }
        name.KeyDown += (_, e) => {
            if (e.Key == Key.Enter) {
                e.Handled = true;
                Confirm();
            } else if (e.Key == Key.Escape) {
                e.Handled = true;
                Cancel();
            }
        };
        panel.Children.Add(Row(name, ToolIcon(FluentGlyph.CheckboxChecked, Confirm, "确定"),
            ToolIcon(FluentGlyph.Dismiss, Cancel, "取消")));
        name.Focus();
        name.SelectAll();
    }

    void AddExtract(Panel panel, DriverSlot slot) {
        if (slot.ReadBase == null || _model is SceneVariable || _section?.ParameterVariables != null) return;
        bool shared = CanExtract(slot);
        var extract = ActionRow(FluentGlyph.ArrowExport, HasLayers(slot) ? "提取为变量…" : "新建变量并绑定…",
            () => BeginExtract(panel, slot), secondary: true);
        extract.IsEnabled = shared;
        if (!shared)
            ToolTip.SetTip(extract, "含局部或缺失来源，无法提取为变量");
        panel.Children.Add(extract);
    }

    void Extract(DriverSlot slot, string name) {
        if (!CanExtract(slot)) return;
        var variable = new SceneVariable {
            Name = name,
            Kind = slot.Kind,
            Value = slot.ReadBase!(_model),
            Unit = slot.Unit,
            DisplayScale = slot.DisplayScale,
            Clamp = slot.Clamp && double.IsFinite(slot.Min) && double.IsFinite(slot.Max),
            Min = double.IsFinite(slot.Min) ? slot.Min : Math.Min(-100, slot.Max),
            Max = double.IsFinite(slot.Max) ? slot.Max : Math.Max(100, slot.Min)
        };
        _workspace.Checkpoint();
        if (HasLayers(slot))
            variable.Drivers.For(SceneVariable.ValueTarget).Operations = DriverTree.Copy(_model.Drivers.Get(slot.Id), _surface.Registry);
        _surface.Document.Variables.Add(variable);
        BindVariable(slot, variable, true);
        _workspace.Checkpoint();
    }
}
