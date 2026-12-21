using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    bool Missing(ValueDriver driver) => driver.SourceId switch {
        DriverSources.Variable => Variable(driver) == null,
        _ => Descriptor(driver) == null || driver.Stacks.Values.Any(stack => stack.Any(Missing))
    };

    string Describe(ValueDriver driver) => driver.SourceId switch {
        DriverSources.Variable => Variable(driver) is { } v ? $"@{v.Name}" : "变量已缺失",
        _ when InlineChild(driver) is { } child => Describe(child),
        _ => _surface.Registry.FindDriverSource(driver.SourceId)?.Label ?? $"来源缺失 · {driver.SourceId}"
    };

    FluentGlyph SourceGlyph(string id) => id switch {
        DriverSources.Variable => FluentGlyph.Braces,
        _ => Enum.TryParse<FluentGlyph>(_surface.Registry.FindDriverSource(id)?.Icon, out var icon)
            ? icon : FluentGlyph.MathFormula
    };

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
            1 => SourceGlyph((InlineChild(layers[0]) ?? layers[0]).SourceId),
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

    IEnumerable<int> Indices(DriverSlot slot, bool inStack = false) {
        var list = Layers(inStack);
        for (int i = 0; i < list.Count; i++)
            if (list[i].Target == slot.Id)
                yield return i;
    }

    bool HasLayers(DriverSlot slot) => _model.Drivers.Any(d => d.Target == slot.Id);
    bool Compatible(DriverSlot slot, SceneVariable variable) =>
        (variable.Kind == slot.Kind || Converters(variable.Kind, slot.Kind).Any()) &&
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
            var icon = Missing(driver) ? FluentGlyph.Warning : SourceGlyph((InlineChild(driver) ?? driver).SourceId);
            var text = driver.Enabled ? Describe(driver) : $"已停用 · {Describe(driver)}";
            var container = Descriptor(driver) is { Stacks.Length: > 0 };
            var sourceBtn = ActionRow(icon, text, () => {
                if (container) OpenStack(slot, driver.Id);
                else ShowPicker(slot, i);
            }, trailingIcon: FluentGlyph.ChevronRight, tip: container ? "编辑子栈" : "更换来源", secondary: !driver.Enabled);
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

    IEnumerable<DriverSourceDescriptor> Converters(DriverValueKind input, DriverValueKind output) =>
        Available.Where(d => d.InputKind == input && d.OutputKind == output && input != output && d.Stacks.Length == 0);

    StackPanel Picker(DriverSlot slot, int replace = -1, bool inStack = false, bool insert = false) {
        var panel = new StackPanel { Spacing = 2 };
        var input = InputAt(slot, replace, inStack);
        var list = Layers(inStack);
        var end = inStack ? CurrentStack?.OutputKind ?? slot.Kind : slot.Kind;
        var next = replace < 0 ? null : list.Skip(replace + (insert ? 0 : 1)).FirstOrDefault(d => d.Target == slot.Id && d.Enabled);
        var target = next == null ? end : Descriptor(next)?.InputKind ?? input;
        var search = new TextBox { PlaceholderText = "搜索变量或操作…", Margin = new Thickness(4) };
        panel.Children.Add(search);
        var choices = new List<(Button Button, string Name, TextBlock Group)>();
        var sections = new Dictionary<string, TextBlock>();
        void Offer(string source, string name, DriverValueKind kind, string category, Guid? variable = null) {
            var conversions = kind == target ? [] : Converters(kind, target).ToArray();
            if (kind != target && conversions.Length == 0) return;
            if (!sections.TryGetValue(category, out var header)) {
                header = SectionCaption(category);
                sections.Add(category, header);
                panel.Children.Add(header);
            }
            var hint = kind == target ? DriverMath.KindLabel(kind) : $"{DriverMath.KindLabel(kind)} → {DriverMath.KindLabel(target)}";
            var button = ActionRow(SourceGlyph(source), name, () => {
                void Apply(DriverSourceDescriptor? conversion) {
                    if (!Choose(slot, source, input, target, replace, variable, false, inStack, insert, conversion))
                        panel.Children.Add(Label("子栈容量、深度或操作数量已达上限。"));
                }
                if (conversions.Length == 0) { Apply(null); return; }
                panel.Children.Clear();
                panel.Children.Add(ActionRow(FluentGlyph.ChevronLeft, $"{name} · {hint}", () => {
                    if (inStack) ShowStackPicker(_stack!, slot, replace, insert);
                    else ShowPicker(slot, replace);
                }));
                panel.Children.Add(SectionCaption("选择转换方式"));
                foreach (var conversion in conversions)
                    panel.Children.Add(ActionRow(SourceGlyph(conversion.Id), conversion.Label, () => Apply(conversion)));
            }, trailing: hint, trailingIcon: conversions.Length == 0 ? null : FluentGlyph.ChevronRight);
            choices.Add((button, name, header));
            panel.Children.Add(button);
        }

        foreach (var v in _document.Variables)
            if (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, v.Id))
                Offer(DriverSources.Variable, v.Name, v.Kind, "场景变量", v.Id);
        foreach (var group in Available.GroupBy(d => d.Category ?? "操作")) {
            foreach (var d in group) {
                if (d.InputKind != null && d.InputKind != input) continue;
                if (d.Stacks.Length != 0 && inStack && _path.Count + 1 >= DriverTree.MaxDepth) continue;
                if (d.InputKind != null && d.OutputKind != target) continue;
                if (d.OutputKind != target && group.Any(other => other.Label == d.Label && other.OutputKind == target)) continue;
                Offer(d.Id, d.Label, d.OutputKind, group.Key);
            }
        }
        var empty = Label("没有匹配的操作", secondary: true);
        panel.Children.Add(empty);
        void Filter() {
            foreach (var header in sections.Values) header.IsVisible = false;
            var query = search.Text?.Trim() ?? "";
            foreach (var (button, name, group) in choices) {
                button.IsVisible = name.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (button.IsVisible) group.IsVisible = true;
            }
            empty.IsVisible = !sections.Values.Any(h => h.IsVisible);
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return panel;
    }

    bool Choose(DriverSlot slot, string source, DriverValueKind input, DriverValueKind target, int index, Guid? variable,
        bool replaceAll, bool inStack, bool insert, DriverSourceDescriptor? conversion) {
        var list = Layers(inStack);
        var current = replaceAll ? list.RemoveAll(d => d.Target == slot.Id) : list;
        var operation = new ValueDriver(slot.Id, source) { VariableId = variable };
        var desc = Descriptor(operation);
        operation = desc?.Initialize?.Invoke(slot, operation) ?? operation;
        ImmutableList<ValueDriver> items = [operation];
        if (conversion != null) {
            var transform = new ValueDriver(slot.Id, conversion.Id);
            items = items.Add(conversion.Initialize?.Invoke(slot, transform) ?? transform);
        }
        bool nested = inStack && CurrentStack != null;
        bool appendVariable = variable.HasValue && index < 0 && current.Any(d => d.Target == slot.Id);
        if (!nested && (desc?.PreferInline == true || appendVariable || conversion != null)) {
            var (wrapper, child) = Wrappers(input, target).FirstOrDefault(w => w.Slot.InlineSingleChild &&
                (w.Slot.MaxCount == null || w.Slot.MaxCount >= items.Count));
            if (wrapper != null) {
                var parent = new ValueDriver(slot.Id, wrapper.Id);
                parent = (wrapper.Initialize?.Invoke(slot, parent) ?? parent).WithStack(child.Id, items);
                if (conversion == null) parent = wrapper.InitializeInline?.Invoke(slot, parent) ?? parent;
                items = [parent];
            }
        }
        if (index < 0) index = current.Count;
        else if (!insert) current = current.RemoveAt(index);
        if (nested && !Room(current.Count + items.Count) || (inStack ? _path.Count : 0) + items.Max(Depth) > DriverTree.MaxDepth ||
            DriverTree.Walk(_model.Drivers).Count() - DriverTree.Walk(list).Count() + DriverTree.Walk(current).Count() +
            DriverTree.Walk(items).Count() > DriverTree.MaxNodes) return false;
        _expanded = index;
        SetLayers(current.InsertRange(index, items), inStack);
        if (!inStack && _flyout.IsOpen && _slots.Count > 1) ShowSlot(slot);
        return true;
    }

    void BindVariable(DriverSlot slot, SceneVariable variable, bool replace) {
        _drop = null;
        _flyout.Hide();
        var conversion = Converters(variable.Kind, slot.Kind).FirstOrDefault();
        if (variable.Kind == slot.Kind || conversion != null)
            Choose(slot, DriverSources.Variable, slot.Kind, slot.Kind, -1, variable.Id, replace, false, false, conversion);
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
