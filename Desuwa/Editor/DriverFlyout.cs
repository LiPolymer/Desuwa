using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton : Button, IDisposable {
    protected override Type StyleKeyOverride => typeof(Button);

    readonly EditorWorkspace _workspace;
    readonly InspectorSection? _section;
    readonly IDrivable _model;
    readonly IReadOnlyList<DriverSlot> _slots;
    readonly SceneSurface _surface;
    readonly IReadOnlyList<SceneVariable> _variables;
    readonly bool _allowHostSources;
    readonly bool _showBadgeCount;
    readonly bool _isInline;
    readonly IExperienceSettings? _experience;
    readonly Flyout _flyout;
    readonly StackPanel _panel = new() { Spacing = 6, Width = 292 };
    readonly ScrollViewer _scroll;
    readonly StackPanel _buttonContent = new() {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Decorator _buttonIconHost = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _buttonBadge = new() { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    (bool Missing, int Count, string? SourceId)? _buttonIconKey;

    TextBlock? _liveReadout;
    DispatcherTimer? _liveReadoutTimer;
    bool _attached;
    SceneVariable? _drop;
    bool _disposed;
    bool _editingParameter;
    long _flyoutClosedTick;

    internal DriverSlotButton(IDrivable model, IReadOnlyList<DriverSlot> slots, SceneSurface surface, EditorWorkspace workspace,
        InspectorSection? section = null, bool allowHostSources = true, bool showBadgeCount = false, bool isInline = false) {
        _workspace = workspace;
        _section = section;
        _model = model;
        _slots = slots;
        _surface = surface;
        _variables = section?.ParameterVariables ?? surface.Document.Variables;
        _allowHostSources = allowHostSources;
        _showBadgeCount = showBadgeCount;
        _isInline = isInline;
        _experience = surface.Services.Get<IExperienceSettings>();

        Classes.Add("driverSlot");
        Height = isInline ? 32 : 28;
        MinWidth = isInline ? 28 : 28;
        VerticalAlignment = VerticalAlignment.Center;

        _buttonContent.Children.Add(_buttonIconHost);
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
        _flyout.Closed += (_, _) => {
            _drop = null;
            _panel.Children.Clear();
            _flyoutClosedTick = Environment.TickCount64;
        };
        Click += (_, _) => {
            if (_slots.Count == 1 && HasLayers(_slots[0])) OpenStack(_slots[0]);
            else if (_flyout.IsOpen) {
                _flyout.Hide();
            } else if (Environment.TickCount64 - _flyoutClosedTick < 250) {
                _flyoutClosedTick = 0;
            } else {
                ShowHome();
                _flyout.ShowAt(this);
            }
        };
        ContextRequested += (sender, e) => {
            e.Handled = true;
            PropertyMenu(e.TryGetPosition(this, out _));
        };

        model.Drivers.Changed += OnModelChanged;
        if (_variables is INotifyCollectionChanged observable) observable.CollectionChanged += OnVariablesChanged;
        if (_experience != null) _experience.PropertyChanged += OnExperienceChanged;
        ListenForDrop(this);
        VariableDrag.Changed += OnDragChanged;
        PointerEntered += OnFieldHover;
        PointerExited += OnFieldHover;
        UpdateAppearance();
    }

    internal Control CreateLiveReadout() {
        _liveReadout = new TextBlock {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 2, 0),
            Opacity = 0.8,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false
        };
        _liveReadout.Bind(TextBlock.ForegroundProperty, _liveReadout.GetResourceObservable("TextFillColorSecondaryBrush"));
        UpdateAppearance();
        return _liveReadout;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateAppearance();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _attached = false;
        StopLiveReadoutTimer();
        base.OnDetachedFromVisualTree(e);
    }

    void OnExperienceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (!_disposed && e.PropertyName is null or "" or nameof(IExperienceSettings.PowerMode))
            UpdateAppearance();
    }

    void OnModelChanged() {
        if (_disposed || _editingParameter)
            return;
        Refresh();
    }

    void OnVariablesChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        if (!_disposed)
            Refresh();
    }

    void Refresh() {
        UpdateAppearance();
        if (_flyout.IsOpen) _flyout.Hide();
        RefreshStack();
    }

    SceneVariable? Variable(Driver driver) => _variables.FirstOrDefault(v => v.Id == driver.VariableId);
    bool Missing(Driver driver) => driver is VariableDriver
        ? Variable(driver) == null
        : Descriptor(driver) == null || driver.Stacks.Any(stack => stack.Value.Operations.Any(Missing));

    string OperationLabel(Driver driver) => driver is VariableDriver
        ? Variable(driver) is { } v ? $"@{v.Name}" : "变量已缺失"
        : Descriptor(driver)?.Label ?? $"来源缺失 · {driver.SourceId}";

    string Describe(Driver driver) => string.IsNullOrWhiteSpace(driver.Name) ? OperationLabel(driver) : driver.Name;

    Control CreateSourceIcon(string id, double size = 14, bool secondary = false) {
        if (id == DriverSources.Variable)
            return MakeIcon(FluentGlyph.Braces, size, secondary);
        if (_surface.Registry.FindDriver(id) is not { } registration)
            return MakeIcon(FluentGlyph.Warning, size, secondary);
        if (registration.IconFactory is not { } factory)
            return MakeIcon(FluentGlyph.Sparkle, size, secondary);
        var control = factory();
        if (control is FluentIcon glyph) {
            glyph.FontSize = size;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            if (secondary)
                glyph.Bind(ForegroundProperty, glyph.GetResourceObservable("TextFillColorSecondaryBrush"));
            return glyph;
        }
        control.VerticalAlignment = VerticalAlignment.Center;
        if (secondary)
            control.Opacity = 0.72;
        return new Viewbox {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Child = control
        };
    }

    internal static FluentIcon MakeIcon(FluentGlyph icon, double size = 14, bool secondary = false) {
        var glyph = new FluentIcon { Icon = icon, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        if (secondary)
            glyph.Bind(ForegroundProperty, glyph.GetResourceObservable("TextFillColorSecondaryBrush"));
        return glyph;
    }

    void UpdateAppearance() {
        IReadOnlyList<Driver> layers = _slots.Count == 1 ? _model.Drivers.Get(_slots[0].Id)
            : _slots.SelectMany(slot => _model.Drivers.Get(slot.Id)).ToList();
        bool missing = layers.Any(Missing);
        bool active = layers.Count > 0;
        string? singleSource = layers.Count == 1 ? layers[0].SourceId : null;
        var iconKey = (missing, layers.Count > 1 ? 2 : layers.Count, singleSource);
        if (_buttonIconKey != iconKey) {
            _buttonIconKey = iconKey;
            _buttonIconHost.Child = missing ? MakeIcon(FluentGlyph.Warning, 14) : layers.Count switch {
                0 => MakeIcon(FluentGlyph.MathFormula, 14),
                1 => CreateSourceIcon(singleSource!, 14),
                _ => MakeIcon(FluentGlyph.Layer, 14)
            };
        }
        bool showCount = _showBadgeCount && layers.Count > 1;
        _buttonBadge.IsVisible = showCount;
        if (showCount)
            _buttonBadge.Text = layers.Count.ToString();

        bool showLiveReadout = _isInline && _liveReadout != null && _slots.Count == 1 && active && !missing && _experience?.PowerMode == true;
        if (_liveReadout != null)
            _liveReadout.IsVisible = showLiveReadout;

        if (showLiveReadout) {
            UpdateLiveReadout(_slots[0], layers);
            EnsureLiveReadoutTimer();
        } else {
            StopLiveReadoutTimer();
            var label = _slots.Count == 1 ? _slots[0].Label : "属性";
            var tip = active ? $"{label} · {string.Join("、", layers.Select(Describe))}" : $"驱动{label} · 选择来源或拖入变量";
            AutomationProperties.SetName(this, tip);
            if (active && _slots.Count == 1 && _slots[0].ReadBase?.Invoke(_model) is { } basis) {
                var result = EvaluateSlot(_slots[0], basis);
                tip += $"\n基础值 {Display(_slots[0], basis)}  →  当前 {Display(_slots[0], result)}";
            }
            ToolTip.SetTip(this, tip);
        }

        Classes.Set("active", active && !missing);
        Classes.Set("missing", missing);
        Classes.Set("dropTarget", _highlight);
        Classes.Set("fieldHover", !active && !missing && !_highlight && _field?.IsPointerOver == true);
    }

    void EnsureLiveReadoutTimer() {
        if (!_attached || _disposed) return;
        if (_liveReadoutTimer == null) {
            _liveReadoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _liveReadoutTimer.Tick += (_, _) => {
                if (_disposed || !_attached || _experience?.PowerMode != true || _slots.Count != 1) {
                    StopLiveReadoutTimer();
                    return;
                }
                var layers = _model.Drivers.Get(_slots[0].Id);
                if (layers.Count == 0) {
                    StopLiveReadoutTimer();
                    return;
                }
                UpdateLiveReadout(_slots[0], layers);
            };
        }
        if (!_liveReadoutTimer.IsEnabled)
            _liveReadoutTimer.Start();
    }

    void StopLiveReadoutTimer() => _liveReadoutTimer?.Stop();

    void UpdateLiveReadout(DriverSlot slot, IReadOnlyList<Driver> layers) {
        string text;
        string tip = $"{slot.Label} · {string.Join(" → ", layers.Select(Describe))}";
        if (slot.Active?.Invoke(_model) == false) {
            text = "停用";
            tip += "\n当前条件不满足，驱动未生效";
        } else if (slot.ReadBase?.Invoke(_model) is { } basis) {
            var result = EvaluateSlot(slot, basis);
            text = Display(slot, result);
            tip += $"\n基础值 {Display(slot, basis)}  →  当前 {text}";
        } else {
            text = "—";
        }
        if (_liveReadout != null) {
            _liveReadout.Text = $"→ {text}";
            ToolTip.SetTip(_liveReadout, tip);
        }
        AutomationProperties.SetName(this, tip);
        ToolTip.SetTip(this, tip);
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
        FluentGlyph? trailingIcon = null, string? tip = null, bool secondary = false) =>
        ActionRow(icon is { } lead ? MakeIcon(lead, 15, secondary: secondary) : null, text, run, trailing, trailingIcon, tip, secondary);

    static Button ActionRow(Control? leadIcon, string text, Action run, string? trailing = null,
        FluentGlyph? trailingIcon = null, string? tip = null, bool secondary = false) {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        if (leadIcon != null)
            grid.Children.Add(leadIcon);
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
        ActionRow((Control?)null, text, run, tip: tip);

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

    bool HasLayers(DriverSlot slot) => _model.Drivers.Get(slot.Id).Count != 0;
    bool Compatible(DriverSlot slot, SceneVariable variable) => Compatible(slot.Kind, variable) &&
        (slot.Kind != DriverValueKind.Resource || CanConnect(slot.Constraint, variable.Value.Constraint) ||
            ResourceConverters(variable.Value.Constraint, slot.Constraint).Any());
    static bool CanConnect(ResourceConstraint? target, ResourceConstraint? source) =>
        target != null && source != null && target.AcceptsOutput(source) != ResourceCompatibility.Incompatible;
    bool Compatible(DriverValueKind target, SceneVariable variable) =>
        (variable.Kind == target || Converters(variable.Kind, target).Any()) &&
        (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, variable.Id));

    void ShowHome() {
        _panel.Children.Clear();
        _scroll.Offset = default;
        if (_drop is { } variable && _variables.Contains(variable)) {
            var matches = _slots.Where(s => Compatible(s, variable)).ToList();
            if (matches.Count > 1) {
                _panel.Children.Add(new StackPanel {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Margin = new Thickness(4, 2, 4, 4),
                    Children = { MakeIcon(FluentGlyph.Braces, 15), Label($"将 {variable.Name} 绑定到…", heading: true) }
                });
                foreach (var slot in matches) {
                    var count = _model.Drivers.Get(slot.Id).Count;
                    _panel.Children.Add(ActionRow(
                        count == 0 ? FluentGlyph.MathFormula : FluentGlyph.Layer,
                        slot.Label,
                        () => {
                            if (count == 0)
                                BindVariable(slot, variable, true);
                            else ShowDropChoice(slot, variable);
                        },
                        trailing: count == 0 ? DriverMath.KindLabel(slot.Kind) : $"{count} 层",
                        trailingIcon: FluentGlyph.ChevronRight));
                }
                return;
            }
            if (matches.Count == 1) {
                if (HasLayers(matches[0])) ShowDropChoice(matches[0], variable);
                else BindVariable(matches[0], variable, false);
                return;
            }
        }
        if (_slots.Count > 1) {
            var header = Label("选择要驱动的属性", heading: true);
            header.Margin = new Thickness(4, 2, 4, 4);
            _panel.Children.Add(header);
            foreach (var slot in _slots) {
                var count = _model.Drivers.Get(slot.Id).Count;
                string? trailing = count == 0 ? DriverMath.KindLabel(slot.Kind) : $"{count} 层";
                _panel.Children.Add(ActionRow(
                    count == 0 ? FluentGlyph.MathFormula : FluentGlyph.Layer,
                    slot.Label,
                    () => {
                        if (HasLayers(slot)) OpenStack(slot);
                        else ShowPicker(slot);
                    },
                    trailing: trailing,
                    trailingIcon: FluentGlyph.ChevronRight,
                    secondary: count == 0));
            }
        } else {
            ShowPicker(_slots[0]);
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

    void ShowPicker(DriverSlot slot) {
        _panel.Children.Clear();
        _scroll.Offset = default;
        var headingText = $"驱动{slot.Label}";
        var title = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(headingText, heading: true), Pill(DriverMath.KindLabel(slot.Kind)) }
        };
        if (_slots.Count > 1)
            _panel.Children.Add(Row(ToolIcon(FluentGlyph.ChevronLeft, ShowHome, "返回"), title));
        else
            _panel.Children.Add(title);

        _panel.Children.Add(Picker(slot));
        if (!HasLayers(slot)) {
            _panel.Children.Add(Divider());
            AddExtract(_panel, slot);
        }
    }

    IEnumerable<DriverRegistration> Converters(DriverValueKind input, DriverValueKind output) =>
        Available.Where(d => d.Input.Kind == input && d.OutputKind == output && input != output && d.Stacks.Length == 0);

    IEnumerable<DriverRegistration> ResourceConverters(ResourceConstraint? source, ResourceConstraint? target) =>
        Available.Where(d => d.InputConstraint != null && CanConnect(d.InputConstraint, source) && CanConnect(target, d.OutputConstraint));

    ResourceConstraint? ResourceTarget(DriverSlot slot, Branch branch) => ParamOf(branch) is { } field
        ? field.Type.CreateDriverSlot(field.Id, field.Label)?.Constraint : slot.Constraint;

    StackPanel Picker(DriverSlot slot, int replace = -1, bool inStack = false, Branch branch = default, bool insert = false) {
        var panel = new StackPanel { Spacing = 2 };
        var input = InputAt(slot, replace, branch);
        var list = Layers(branch, slot);
        var next = replace < 0 ? null : list.Skip(replace + (insert ? 0 : 1)).FirstOrDefault(d => d.IsEnabled);
        var target = next == null ? EndKind(slot, branch) : Descriptor(next)?.Signature(next).Input.Kind ?? input;
        var search = new TextBox { PlaceholderText = "搜索变量或操作…", Margin = new Thickness(4) };
        panel.Children.Add(search);
        TextBlock? limitWarning = null;
        var choices = new List<(Button Button, string Name, TextBlock Group)>();
        var sections = new Dictionary<string, TextBlock>();
        var resource = (next == null ? null : Descriptor(next)?.InputConstraint) ?? ResourceTarget(slot, branch);
        var upstream = ResourceTarget(slot, branch);
        for (int i = 0; i < list.Count && (replace < 0 || i < replace); i++) {
            if (!list[i].IsEnabled) continue;
            if (list[i] is VariableDriver variable) upstream = _variables.FirstOrDefault(v => v.Id == variable.VariableId)?.Value.Constraint;
            else if (Descriptor(list[i]) is { OutputConstraint: { } output }) upstream = output;
        }
        void Offer(string source, string name, DriverValueKind kind, string category, Guid? variable = null, ResourceConstraint? output = null) {
            bool convertResource = target == DriverValueKind.Resource && output != null && !CanConnect(resource, output);
            var conversions = convertResource ? ResourceConverters(output, resource).ToArray() : kind == target ? [] : Converters(kind, target).ToArray();
            if (convertResource && conversions.Length == 0) return;
            if (kind != target && conversions.Length == 0 && !inStack) return;
            if (!sections.TryGetValue(category, out var header)) {
                header = SectionCaption(category);
                sections.Add(category, header);
                panel.Children.Add(header);
            }
            var hint = convertResource ? $"{output!.Name} → {resource!.Name}" : kind == target ? output?.Name ?? DriverMath.KindLabel(kind) : conversions.Length == 0
                ? $"{DriverMath.KindLabel(kind)} · 类型不匹配" : $"{DriverMath.KindLabel(kind)} → {DriverMath.KindLabel(target)}";
            var button = ActionRow(CreateSourceIcon(source, 15), name, () => {
                void Apply(DriverRegistration? conversion) {
                    if (!Choose(slot, source, replace, variable, false, inStack, branch, insert, conversion)) {
                        if (limitWarning == null) {
                            limitWarning = Label("已达上限", secondary: true);
                            panel.Children.Add(limitWarning);
                        }
                    }
                }
                if (conversions.Length == 0) { Apply(null); return; }
                if (convertResource && conversions.Length == 1 && !inStack) { Apply(conversions[0]); return; }
                panel.Children.Clear();
                panel.Children.Add(ActionRow(FluentGlyph.ChevronLeft, $"{name} · {hint}", () => {
                    if (inStack) ShowStackPicker(branch, replace, insert);
                    else ShowPicker(slot);
                }));
                panel.Children.Add(SectionCaption("选择转换方式"));
                foreach (var conversion in conversions)
                    panel.Children.Add(ActionRow(CreateSourceIcon(conversion.Id, 15), conversion.Label, () => Apply(conversion)));
                if (inStack) panel.Children.Add(ActionButton("仅添加原始输出", () => Apply(null)));
            }, trailing: hint, trailingIcon: conversions.Length == 0 ? null : FluentGlyph.ChevronRight);
            choices.Add((button, name, header));
            panel.Children.Add(button);
        }

        var category = _workspace.EditingPrefab || _section?.ParameterVariables != null ? "预置变量" : "场景变量";
        foreach (var v in _variables)
            if ((target != DriverValueKind.Resource || v.Value.Constraint != null) &&
                (_model is not SceneVariable self || !_surface.WouldCreateVariableCycle(self.Id, v.Id)))
                Offer(DriverSources.Variable, v.Name, v.Kind, category, v.Id, v.Value.Constraint);
        foreach (var group in Available.GroupBy(d => d.Category ?? "操作")) {
            foreach (var d in group) {
                if (!Accepts(d, input)) continue;
                if (d.InputConstraint != null && !CanConnect(d.InputConstraint, upstream)) continue;
                if (d.OutputConstraint != null && target != DriverValueKind.Resource) continue;
                if (target == DriverValueKind.Resource && d.TransparentStack == null && d.OutputKind != target) continue;
                if (d.Stacks.Length != 0 && Nesting(branch) + 1 >= DriverTree.MaxDepth) continue;
                if (d.OutputKind != target && group.Any(other => other.Label == d.Label && other.OutputKind == target && Accepts(other, input))) continue;
                Offer(d.Id, d.Label, d.TransparentStack != null ? input : d.OutputKind, group.Key, output: d.OutputConstraint);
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

    bool Choose(DriverSlot slot, string source, int index, Guid? variable, bool replaceAll,
        bool inStack, Branch branch, bool insert, DriverRegistration? conversion) {
        var list = Layers(branch, slot);
        var current = replaceAll ? ImmutableList<Driver>.Empty : list;
        if (variable is { } id && (!_variables.Any(v => v.Id == id) ||
            _model is SceneVariable self && _surface.WouldCreateVariableCycle(self.Id, id))) return false;
        var context = ParamOf(branch) is { } p
            ? new DriverSlot(slot.Id, p.Label, p.SignalKind!.Value, Min: p.Min, Max: p.Max, DefaultAmount: 1)
            : SlotOf(branch) is { } s && s.OutputKind != slot.Kind && Descriptor(At(branch.Owner))?.TransparentStack != s.Id
                ? new DriverSlot(slot.Id, s.Label, s.OutputKind) : slot;
        var operation = variable is { } reference ? new VariableDriver(reference) : _surface.Registry.FindDriver(source)!.Create(context);
        ImmutableList<Driver> items = [operation];
        if (conversion != null) items = items.Add(conversion.Create(context));
        bool configureConversion = conversion != null && (variable != null || conversion.InputConstraint == null) && (items[^1].GetFields().Count > 0 || _surface.Registry[conversion.Id].GetInspector(false) != null);
        int removed = replaceAll ? DriverTree.Walk(list).Count() : 0;
        if (index < 0) index = current.Count;
        else if (!insert) {
            removed = DriverTree.Walk([current[index]]).Count();
            current = current.RemoveAt(index);
        }
        if (!Room(branch, current.Count + items.Count) || Nesting(branch) + items.Max(Depth) > DriverTree.MaxDepth ||
            NodeCount - removed + DriverTree.Walk(items).Count() > DriverTree.MaxNodes) return false;
        if (inStack) {
            Reveal(branch);
            SelectOnly(configureConversion ? items[^1].Id : operation.Id);
            if (Descriptor(operation) is { Stacks.Length: > 0 }) _expanded.Add(operation.Id);
        }
        StackFor(branch, slot).Operations = current.InsertRange(index, items);
        if (!inStack && configureConversion) OpenStack(slot, items[^1].Id);
        else if (!inStack && variable == null) OpenStack(slot, operation.Id);
        return true;
    }

    void BindVariable(DriverSlot slot, SceneVariable variable, bool replace, Branch? destination = null) {
        bool inStack = destination.HasValue;
        var branch = destination.GetValueOrDefault();
        var target = EndKind(slot, branch);
        void Apply(DriverRegistration? conversion) {
            if (!inStack) _flyout.Hide();
            Choose(slot, DriverSources.Variable, -1, variable.Id, replace, inStack, branch, false, conversion);
        }
        var constraint = ResourceTarget(slot, branch);
        if (variable.Kind == target && (target != DriverValueKind.Resource || CanConnect(constraint, variable.Value.Constraint))) {
            Apply(null);
            return;
        }
        var choices = target == DriverValueKind.Resource ? ResourceConverters(variable.Value.Constraint, constraint).ToArray()
            : Converters(variable.Kind, target).ToArray();
        if (choices.Length == 1) Apply(choices[0]);
        else if (choices.Length > 1) {
            var panel = inStack ? _stack!.Inspector : _panel;
            if (inStack) UnmountInspector();
            panel.Children.Clear();
            if (inStack) {
                _inTransientInspector = true;
                _stack!.InspectorScroll.Offset = default;
            } else _scroll.Offset = default;
            panel.Children.Add(SectionCaption($"{variable.Name} → {DriverMath.KindLabel(target)} · 选择转换方式"));
            foreach (var conversion in choices)
                panel.Children.Add(ActionRow(CreateSourceIcon(conversion.Id, 15), conversion.Label, () => Apply(conversion)));
            if (inStack) panel.Children.Add(ActionButton("取消", RefreshStack));
        }
    }


    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        StopLiveReadoutTimer();
        _liveReadoutTimer = null;
        _stack?.Close();
        _flyout.Hide();
        if (_variables is INotifyCollectionChanged observable) observable.CollectionChanged -= OnVariablesChanged;
        if (_experience != null) _experience.PropertyChanged -= OnExperienceChanged;
        _model.Drivers.Changed -= OnModelChanged;
        VariableDrag.Changed -= OnDragChanged;
        StopListening(this);
        if (_field != null) {
            _field.PointerEntered -= OnFieldHover;
            _field.PointerExited -= OnFieldHover;
            _field.ContextRequested -= OnFieldContext;
            StopListening(_field);
        }
    }
}
