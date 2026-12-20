using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton : Button, IDisposable {
    protected override Type StyleKeyOverride => typeof(Button);

    readonly IDrivable _model;
    readonly IReadOnlyList<DriverSlot> _slots;
    readonly SceneSurface _surface;
    readonly SceneDocument _document;
    readonly bool _allowHostSources;
    readonly bool _showBadgeCount;
    readonly Flyout _flyout;
    readonly StackPanel _panel = new() { Spacing = 6, Width = 292 };
    readonly ScrollViewer _scroll;
    readonly StackPanel _buttonContent = new() {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly FluentIcon _buttonIcon = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _buttonBadge = new() { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    DriverSlot _slot;
    SceneVariable? _drop;
    bool _disposed;
    bool _editingParameter;

    internal DriverSlotButton(IDrivable model, IReadOnlyList<DriverSlot> slots, SceneSurface surface,
        bool allowHostSources = true, bool showBadgeCount = false, bool isInline = false) {
        _model = model;
        _slots = slots;
        _slot = slots[0];
        _surface = surface;
        _document = surface.Document;
        _allowHostSources = allowHostSources;
        _showBadgeCount = showBadgeCount;

        Classes.Add("driverSlot");
        Height = isInline ? 32 : 28;
        MinWidth = isInline ? 28 : 28;
        VerticalAlignment = VerticalAlignment.Center;

        _buttonContent.Children.Add(_buttonIcon);
        _buttonContent.Children.Add(_buttonBadge);
        Content = _buttonContent;

        _scroll = new ScrollViewer {
            MaxHeight = 440,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _panel
        };
        _flyout = new Flyout {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = _scroll
        };
        _flyout.Opening += (_, _) => ShowHome();
        _flyout.Closed += (_, _) => {
            _drop = null;
            _panel.Children.Clear();
        };
        Flyout = _flyout;

        if (model is INotifyPropertyChanged notify)
            notify.PropertyChanged += OnModelChanged;
        _document.Variables.CollectionChanged += OnVariablesChanged;
        ListenForDrop(this);
        VariableDrag.Changed += OnDragChanged;
        PointerEntered += OnFieldHover;
        PointerExited += OnFieldHover;
        UpdateAppearance();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateAppearance();
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (_disposed || e.PropertyName != nameof(IDrivable.Drivers) || _editingParameter)
            return;
        Refresh();
    }

    void OnVariablesChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        if (!_disposed)
            Refresh();
    }

    void Refresh() {
        UpdateAppearance();
        if (_flyout.IsOpen)
            ShowHome();
        RefreshStack();
    }

    SceneVariable? Variable(ValueDriver driver) => _document.Variables.FirstOrDefault(v => v.Id == driver.VariableId);
    bool Missing(ValueDriver driver) => driver.SourceId == DriverSources.Variable
        ? Variable(driver) == null
        : _surface.Registry.FindDriverSource(driver.SourceId) == null;

    string Describe(ValueDriver driver) => driver.SourceId == DriverSources.Variable
        ? Variable(driver) is { } v ? v.Name : "变量已缺失"
        : _surface.Registry.FindDriverSource(driver.SourceId)?.Label ?? $"来源缺失 · {driver.SourceId}";

    internal static FluentGlyph SourceGlyph(string id) {
        if (id == DriverSources.Variable) return FluentGlyph.Braces;
        if (id == DriverSources.Wave) return FluentGlyph.Pulse;
        if (id == DriverSources.Spin) return FluentGlyph.ArrowRotateClockwise;
        if (id == DriverSources.PointerX) return FluentGlyph.ArrowsBidirectional;
        if (id == DriverSources.PointerY) return FluentGlyph.ArrowAutofitHeight;
        if (id == DriverSources.Hover) return FluentGlyph.CursorHover;
        if (id.Contains("audio", StringComparison.OrdinalIgnoreCase)) return FluentGlyph.SoundWaveCircle;
        return FluentGlyph.MathFormula;
    }

    internal static FluentIcon MakeIcon(FluentGlyph icon, double size = 14, bool secondary = false) {
        var glyph = new FluentIcon { Icon = icon, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        if (secondary)
            glyph.Bind(ForegroundProperty, glyph.GetResourceObservable("TextFillColorSecondaryBrush"));
        return glyph;
    }

    void UpdateAppearance() {
        var layers = _model.Drivers.Where(d => _slots.Any(s => s.Id == d.Target)).ToList();
        bool missing = layers.Any(Missing);
        bool active = layers.Count > 0;

        _buttonIcon.Icon = missing ? FluentGlyph.Warning : layers.Count switch {
            0 => FluentGlyph.MathFormula,
            1 => SourceGlyph(layers[0].SourceId),
            _ => FluentGlyph.Layer
        };
        bool showCount = _showBadgeCount && layers.Count > 1;
        _buttonBadge.IsVisible = showCount;
        if (showCount)
            _buttonBadge.Text = layers.Count.ToString();

        var label = _slots.Count == 1 ? _slots[0].Label : "属性";
        var tip = active ? $"{label} · {string.Join("、", layers.Select(Describe))}" : $"驱动{label} · 选择来源或拖入变量";
        AutomationProperties.SetName(this, tip);
        if (active && _slots.Count == 1 && _slots[0].ReadBase?.Invoke(_model) is { } basis) {
            var result = EvaluateSlot(_slots[0], basis);
            tip += $"\n基础值 {Display(_slots[0], basis)}  →  当前 {Display(_slots[0], result)}";
        }
        ToolTip.SetTip(this, tip);

        Classes.Set("active", active && !missing);
        Classes.Set("missing", missing);
        Classes.Set("dropTarget", _highlight);
        Classes.Set("fieldHover", !active && !missing && !_highlight && _field?.IsPointerOver == true);
    }

    static TextBlock Label(string text, bool heading = false, bool secondary = false) {
        var block = new TextBlock {
            Text = text,
            FontSize = heading ? 14 : 12,
            FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var key = secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush";
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(key));
        return block;
    }

    static TextBlock SectionCaption(string text) {
        var block = new TextBlock {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(8, 6, 8, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("TextFillColorSecondaryBrush"));
        return block;
    }

    static Control Divider() {
        var border = new Border();
        border.Classes.Add("driverDivider");
        return border;
    }

    static Control Pill(string text) {
        var label = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("TextFillColorSecondaryBrush"));
        var border = new Border { Child = label };
        border.Classes.Add("driverPill");
        return border;
    }

    static Button ToolIcon(FluentGlyph icon, Action run, string tip) {
        var button = new Button { Content = MakeIcon(icon, 14) };
        button.Classes.Add("tool");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => run();
        return button;
    }

    static Button ActionRow(FluentGlyph? icon, string text, Action run, string? trailing = null,
        FluentGlyph? trailingIcon = null, string? tip = null, bool secondary = false) {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        if (icon is { } lead) {
            var leadIcon = MakeIcon(lead, 15, secondary: secondary);
            grid.Children.Add(leadIcon);
        }
        var label = Label(text, secondary: secondary);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (!string.IsNullOrEmpty(trailing)) {
            var right = Label(trailing, secondary: true);
            right.FontSize = 11;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        if (trailingIcon is { } tail) {
            var tailIcon = MakeIcon(tail, 13, secondary: true);
            Grid.SetColumn(tailIcon, 3);
            grid.Children.Add(tailIcon);
        }

        var button = new Button { Content = grid };
        button.Classes.Add("driverAction");
        if (tip != null) {
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
        }
        button.Click += (_, _) => run();
        return button;
    }

    static Button ActionButton(string text, Action run, string? tip = null) =>
        ActionRow(null, text, run, tip: tip);

    static Grid Row(Control main, params Control[] actions) {
        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*" + string.Concat(Enumerable.Repeat(",Auto", actions.Length))),
            ColumnSpacing = 4
        };
        grid.Children.Add(main);
        foreach (var action in actions) {
            Grid.SetColumn(action, grid.Children.Count);
            grid.Children.Add(action);
        }
        return grid;
    }

    IEnumerable<int> Indices(DriverSlot slot) {
        for (int i = 0; i < _model.Drivers.Count; i++)
            if (_model.Drivers[i].Target == slot.Id)
                yield return i;
    }

    bool HasLayers(DriverSlot slot) => _model.Drivers.Any(d => d.Target == slot.Id);
    bool Compatible(DriverSlot slot, SceneVariable variable) =>
        DriverMath.CompatibleCombines(slot.Kind, variable.Kind).Count != 0 &&
        (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, variable.Id));

    void ShowHome() {
        _panel.Children.Clear();
        _scroll.Offset = default;
        if (_drop is { } variable && _document.Variables.Contains(variable)) {
            var matches = _slots.Where(s => Compatible(s, variable)).ToList();
            if (matches.Count > 1) {
                _panel.Children.Add(new StackPanel {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Margin = new Thickness(4, 2, 4, 4),
                    Children = { MakeIcon(FluentGlyph.Braces, 15), Label($"将 {variable.Name} 绑定到…", heading: true) }
                });
                foreach (var slot in matches) {
                    var count = Indices(slot).Count();
                    _panel.Children.Add(ActionRow(
                        count == 0 ? FluentGlyph.MathFormula : FluentGlyph.Layer,
                        slot.Label,
                        () => {
                            if (count == 0)
                                BindVariable(slot, variable, true);
                            else {
                                _slot = slot;
                                ShowDropChoice(slot, variable);
                            }
                        },
                        trailing: count == 0 ? DriverMath.KindLabel(slot.Kind) : $"{count} 层",
                        trailingIcon: FluentGlyph.ChevronRight));
                }
                return;
            }
            if (matches.Count == 1) {
                ShowDropChoice(matches[0], variable);
                return;
            }
        }
        if (_slots.Count > 1) {
            var header = Label("选择要驱动的属性", heading: true);
            header.Margin = new Thickness(4, 2, 4, 4);
            _panel.Children.Add(header);
            foreach (var slot in _slots) {
                var count = Indices(slot).Count();
                string? trailing = count == 0 ? DriverMath.KindLabel(slot.Kind) : $"{count} 层";
                _panel.Children.Add(ActionRow(
                    count == 0 ? FluentGlyph.MathFormula : FluentGlyph.Layer,
                    slot.Label,
                    () => ShowSlot(slot),
                    trailing: trailing,
                    trailingIcon: FluentGlyph.ChevronRight,
                    secondary: count == 0));
            }
        } else {
            ShowSlot(_slots[0]);
        }
    }

    void ShowDropChoice(DriverSlot slot, SceneVariable variable) {
        _panel.Children.Clear();
        _scroll.Offset = default;
        _panel.Children.Add(new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(4, 2, 4, 4),
            Children = { MakeIcon(FluentGlyph.Braces, 15), Label($"{variable.Name} → {slot.Label}", heading: true) }
        });
        _panel.Children.Add(ActionRow(FluentGlyph.ArrowSwap, "替换该属性的全部驱动", () => BindVariable(slot, variable, true)));
        _panel.Children.Add(ActionRow(FluentGlyph.Add, "追加到堆栈末尾", () => BindVariable(slot, variable, false)));
    }

    void ShowSlot(DriverSlot slot) {
        _slot = slot;
        _panel.Children.Clear();
        _scroll.Offset = default;
        if (!HasLayers(slot)) {
            ShowPicker(slot);
            return;
        }

        var title = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(slot.Label, heading: true), Pill(DriverMath.KindLabel(slot.Kind)) }
        };
        var addBtn = ToolIcon(FluentGlyph.Add, () => ShowPicker(slot), "添加驱动层");
        _panel.Children.Add(_slots.Count > 1
            ? Row(Row(ToolIcon(FluentGlyph.ChevronLeft, ShowHome, "返回"), title), addBtn)
            : Row(title, addBtn));
        _panel.Children.Add(Divider());

        var indices = Indices(slot).ToList();
        foreach (int i in indices) {
            var driver = _model.Drivers[i];
            var icon = Missing(driver) ? FluentGlyph.Warning : SourceGlyph(driver.SourceId);
            var text = driver.Enabled ? Describe(driver) : $"已停用 · {Describe(driver)}";
            var sourceBtn = ActionRow(icon, text, () => ShowPicker(slot, i),
                trailingIcon: FluentGlyph.ChevronRight, tip: "更换来源", secondary: !driver.Enabled);
            var removeBtn = ToolIcon(FluentGlyph.Dismiss, () => Remove(i), "移除此驱动");
            var layerBody = new StackPanel { Spacing = 8, Children = { Row(sourceBtn, removeBtn) } };
            if (indices.Count == 1 && !Missing(driver))
                layerBody.Children.Add(Parameters(slot, i));
            var card = new Border { Padding = new Thickness(6), Child = layerBody };
            card.Classes.Add("driverCard");
            _panel.Children.Add(card);
        }

        _panel.Children.Add(Divider());
        _panel.Children.Add(ActionRow(FluentGlyph.Layer, "打开驱动器堆栈", () => OpenStack(slot),
            trailingIcon: FluentGlyph.Open, secondary: true));
        AddExtract(_panel, slot);
    }

    void ShowPicker(DriverSlot slot, int replace = -1) {
        _panel.Children.Clear();
        _scroll.Offset = default;
        var headingText = replace >= 0 ? $"更换来源 · {slot.Label}" : $"驱动{slot.Label}";
        var title = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(headingText, heading: true), Pill(DriverMath.KindLabel(slot.Kind)) }
        };
        if (HasLayers(slot) || _slots.Count > 1)
            _panel.Children.Add(Row(ToolIcon(FluentGlyph.ChevronLeft, ShowHome, "返回"), title));
        else
            _panel.Children.Add(title);

        _panel.Children.Add(Picker(slot, replace));
        if (!HasLayers(slot)) {
            _panel.Children.Add(Divider());
            AddExtract(_panel, slot);
        }
    }

    StackPanel Picker(DriverSlot slot, int replace = -1) {
        var panel = new StackPanel { Spacing = 2 };
        var search = new TextBox {
            PlaceholderText = "搜索变量或信号源…",
            Margin = new Thickness(0, 4, 0, 2)
        };
        panel.Children.Add(search);

        var variablesHeader = SectionCaption("场景变量");
        var sourcesHeader = SectionCaption("信号源");
        var choices = new List<(Button Button, string Name, TextBlock Group)>();

        panel.Children.Add(variablesHeader);
        foreach (var v in _document.Variables.Where(v => Compatible(slot, v))) {
            var button = ActionRow(FluentGlyph.Braces, v.Name, () => {
                if (_document.Variables.Contains(v) && Compatible(slot, v))
                    Choose(slot, DriverSources.Variable, v.Kind, replace, v.Id);
            }, trailing: DriverMath.KindLabel(v.Kind));
            choices.Add((button, v.Name, variablesHeader));
            panel.Children.Add(button);
        }

        panel.Children.Add(sourcesHeader);
        foreach (var factory in _surface.Registry.DriverSources.Values) {
            var d = factory.Descriptor;
            if (d.Id == DriverSources.Variable || (!_allowHostSources && d.Scope == DriverSourceScope.Host) ||
                DriverMath.CompatibleCombines(slot.Kind, d.OutputKind).Count == 0)
                continue;
            var button = ActionRow(SourceGlyph(d.Id), d.Label, () => Choose(slot, d.Id, d.OutputKind, replace));
            choices.Add((button, d.Label, sourcesHeader));
            panel.Children.Add(button);
        }

        var empty = Label("没有匹配的来源", secondary: true);
        empty.Margin = new Thickness(8, 8);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(empty);

        void Filter() {
            variablesHeader.IsVisible = sourcesHeader.IsVisible = false;
            var query = search.Text?.Trim() ?? "";
            foreach (var (button, name, group) in choices) {
                button.IsVisible = name.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (button.IsVisible)
                    group.IsVisible = true;
            }
            empty.IsVisible = !variablesHeader.IsVisible && !sourcesHeader.IsVisible;
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return panel;
    }

    void Choose(DriverSlot slot, string source, DriverValueKind kind, int replace, Guid? id = null, bool replaceAll = false) {
        var combine = source == DriverSources.Variable && kind == slot.Kind
            ? DriverCombine.Override
            : DriverMath.DefaultCombine(slot.Kind, kind);
        if (!replaceAll && replace < 0 && HasLayers(slot) && id.HasValue && slot.Kind == DriverValueKind.Number)
            combine = DriverCombine.Add;
        var driver = new ValueDriver(slot.Id, source, combine,
            id.HasValue && combine == DriverCombine.Add ? 1 : DriverMath.DefaultAmount(combine, slot),
            Smoothing: id.HasValue ? 0 : .15,
            VariableId: id,
            ColorValue: combine == DriverCombine.Lerp ? Colors.DeepSkyBlue : null,
            TextValue: combine == DriverCombine.Select ? "" : null);
        var current = replaceAll ? _model.Drivers.RemoveAll(d => d.Target == slot.Id) : _model.Drivers;
        _expanded = replace < 0 ? current.Count : replace;
        _model.Drivers = replace < 0 ? current.Add(driver) : current.SetItem(replace, driver);
        if (_flyout.IsOpen && _slots.Count > 1)
            ShowSlot(slot);
    }

    void BindVariable(DriverSlot slot, SceneVariable variable, bool replace) {
        _drop = null;
        _flyout.Hide();
        Choose(slot, DriverSources.Variable, variable.Kind, -1, variable.Id, replaceAll: replace);
    }

    void Remove(int index) => _model.Drivers = _model.Drivers.RemoveAt(index);

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _stack?.Close();
        _flyout.Hide();
        _document.Variables.CollectionChanged -= OnVariablesChanged;
        if (_model is INotifyPropertyChanged notify)
            notify.PropertyChanged -= OnModelChanged;
        VariableDrag.Changed -= OnDragChanged;
        StopListening(this);
        if (_field != null) {
            _field.PointerEntered -= OnFieldHover;
            _field.PointerExited -= OnFieldHover;
            StopListening(_field);
        }
    }
}
