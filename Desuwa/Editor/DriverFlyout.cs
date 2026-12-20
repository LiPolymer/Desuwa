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

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton : Button, IDisposable {
    readonly IDrivable _model;
    readonly IReadOnlyList<DriverSlot> _slots;
    readonly SceneSurface _surface;
    readonly SceneDocument _document;
    readonly bool _allowHostSources;
    readonly bool _showBadgeCount;
    readonly Flyout _flyout;
    readonly StackPanel _panel = new() { Spacing = 6, Width = 276 };
    readonly ScrollViewer _scroll;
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
        Height = isInline ? 32 : 28;
        MinWidth = isInline ? 25 : 28;
        MinHeight = 0;
        Padding = new Thickness(4, 0);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(5);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        FontWeight = FontWeight.SemiBold;
        _scroll = new ScrollViewer { MaxHeight = 420, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _panel };
        _flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = _scroll };
        _flyout.Opening += (_, _) => ShowHome();
        _flyout.Closed += (_, _) => { _drop = null; _panel.Children.Clear(); };
        Flyout = _flyout;
        if (model is INotifyPropertyChanged notify)
            notify.PropertyChanged += OnModelChanged;
        _document.Variables.CollectionChanged += OnVariablesChanged;
        if (slots.Count == 1) {
            ListenForDrop(this);
            VariableDrag.Changed += OnDragChanged;
        }
        ActualThemeVariantChanged += (_, _) => UpdateAppearance();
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
    bool Missing(ValueDriver driver) => driver.SourceId == DriverSources.Variable ? Variable(driver) == null : _surface.Registry.FindDriverSource(driver.SourceId) == null;
    string Describe(ValueDriver driver) => driver.SourceId == DriverSources.Variable
        ? Variable(driver) is { } v ? $"@{v.Name}" : "变量已缺失"
        : _surface.Registry.FindDriverSource(driver.SourceId)?.Label ?? $"来源缺失 · {driver.SourceId}";

    static string Glyph(string id) => id switch {
        DriverSources.Variable => "@", DriverSources.Wave => "∿", DriverSources.Spin => "↻",
        DriverSources.PointerX => "↔", DriverSources.PointerY => "↕", DriverSources.Hover => "◎", _ => "ƒx"
    };

    void UpdateAppearance() {
        var layers = _model.Drivers.Where(d => _slots.Any(s => s.Id == d.Target)).ToList();
        bool missing = layers.Any(Missing);
        bool active = layers.Count > 0;
        string icon = missing ? "!" : layers.Count switch { 0 => "ƒx", 1 => Glyph(layers[0].SourceId), _ => "≡" };
        Content = _showBadgeCount && layers.Count > 1 ? $"{icon} {layers.Count}" : icon;
        var label = _slots.Count == 1 ? _slots[0].Label : "属性";
        var tip = active ? $"{label} · {string.Join("、", layers.Select(Describe))}" : $"驱动{label} · 选择来源或拖入变量";
        AutomationProperties.SetName(this, tip);
        if (active && _slots.Count == 1 && _slots[0].ReadBase?.Invoke(_model) is { } basis) {
            var result = EvaluateSlot(_slots[0], basis);
            tip += $"\n基础值 {Display(_slots[0], basis)}  →  当前 {Display(_slots[0], result)}";
        }
        ToolTip.SetTip(this, tip);
        var key = missing ? "SystemFillColorCautionBrush" : active || _highlight ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush";
        Foreground = this.TryFindResource(key, ActualThemeVariant, out var fg) ? fg as IBrush : null;
        BorderBrush = active || _highlight ? Foreground : Brushes.Transparent;
        Background = _highlight && this.TryFindResource("AccentFillColorTertiaryBrush", ActualThemeVariant, out var brush) ? brush as IBrush : Brushes.Transparent;
        Opacity = active || _highlight || IsPointerOver || _field?.IsPointerOver == true ? 1 : .58;
    }

    static TextBlock Label(string text, bool heading = false) => new() {
        Text = text, FontSize = heading ? 14 : 12, FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
        Opacity = heading ? 1 : .75, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    static Button ActionButton(string text, Action run, string? tip = null) {
        var button = new Button {
            Content = Label(text), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(7, 4), MinHeight = 28, MinWidth = 26, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        if (tip != null) {
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
        }
        button.Click += (_, _) => run();
        return button;
    }

    static Grid Row(Control main, params Control[] actions) {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*" + string.Concat(Enumerable.Repeat(",Auto", actions.Length))), ColumnSpacing = 3 };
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
        if (_drop is { } variable && _document.Variables.Contains(variable) && Compatible(_slot, variable)) {
            _panel.Children.Add(Label($"@{variable.Name} → {_slot.Label}", true));
            _panel.Children.Add(ActionButton("替换该属性的全部驱动", () => BindVariable(_slot, variable, true)));
            _panel.Children.Add(ActionButton("追加到堆栈末尾", () => BindVariable(_slot, variable, false)));
        } else if (_slots.Count > 1) {
            _panel.Children.Add(Label("选择要驱动的属性", true));
            foreach (var slot in _slots) {
                var count = Indices(slot).Count();
                _panel.Children.Add(ActionButton(count == 0 ? slot.Label : $"{slot.Label} · {count} 层", () => ShowSlot(slot)));
            }
        } else {
            ShowSlot(_slots[0]);
        }
    }

    void ShowSlot(DriverSlot slot) {
        _slot = slot;
        _panel.Children.Clear();
        _scroll.Offset = default;
        if (!HasLayers(slot)) {
            ShowPicker(slot);
            return;
        }
        _panel.Children.Add(Row(Label(slot.Label, true), ActionButton("＋ 添加", () => ShowPicker(slot))));
        var indices = Indices(slot).ToList();
        foreach (int i in indices) {
            var driver = _model.Drivers[i];
            var source = ActionButton($"{(driver.Enabled ? "" : "已停用 · ")}{Describe(driver)}  ›", () => ShowPicker(slot, i), "更换来源");
            _panel.Children.Add(Row(source, ActionButton("×", () => Remove(i), "移除此驱动")));
            if (indices.Count == 1 && !Missing(driver))
                _panel.Children.Add(Parameters(slot, i));
        }
        _panel.Children.Add(new Separator());
        _panel.Children.Add(ActionButton("打开驱动器堆栈  ›", () => OpenStack(slot)));
        AddExtract(_panel, slot);
    }

    void ShowPicker(DriverSlot slot, int replace = -1) {
        _panel.Children.Clear();
        _scroll.Offset = default;
        var title = Label(replace >= 0 ? $"更换来源 · {slot.Label}" : $"驱动{slot.Label}", true);
        _panel.Children.Add(HasLayers(slot) || _slots.Count > 1 ? Row(title, ActionButton("返回", ShowHome)) : title);
        _panel.Children.Add(Picker(slot, replace));
        if (!HasLayers(slot))
            AddExtract(_panel, slot);
    }

    StackPanel Picker(DriverSlot slot, int replace = -1) {
        var panel = new StackPanel { Spacing = 2 };
        var search = new TextBox { PlaceholderText = "搜索变量或信号源…", Margin = new Thickness(0, 3) };
        panel.Children.Add(search);
        var variables = Label("场景变量");
        var sources = Label("信号源");
        var choices = new List<(Button Button, string Name, TextBlock Group)>();
        panel.Children.Add(variables);
        foreach (var v in _document.Variables.Where(v => Compatible(slot, v))) {
            var button = ActionButton($"@   {v.Name}  ·  {DriverMath.KindLabel(v.Kind)}", () => {
                if (_document.Variables.Contains(v) && Compatible(slot, v))
                    Choose(slot, DriverSources.Variable, v.Kind, replace, v.Id);
            });
            choices.Add((button, v.Name, variables));
            panel.Children.Add(button);
        }
        panel.Children.Add(sources);
        foreach (var factory in _surface.Registry.DriverSources.Values) {
            var d = factory.Descriptor;
            if (d.Id == DriverSources.Variable || (!_allowHostSources && d.Scope == DriverSourceScope.Host) ||
                DriverMath.CompatibleCombines(slot.Kind, d.OutputKind).Count == 0)
                continue;
            var button = ActionButton($"{Glyph(d.Id)}   {d.Label}", () => Choose(slot, d.Id, d.OutputKind, replace));
            choices.Add((button, d.Label, sources));
            panel.Children.Add(button);
        }
        var empty = Label("没有匹配的来源");
        panel.Children.Add(empty);
        void Filter() {
            variables.IsVisible = sources.IsVisible = false;
            foreach (var (button, name, group) in choices) {
                button.IsVisible = name.Contains(search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
                if (button.IsVisible)
                    group.IsVisible = true;
            }
            empty.IsVisible = !variables.IsVisible && !sources.IsVisible;
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return panel;
    }

    void Choose(DriverSlot slot, string source, DriverValueKind kind, int replace, Guid? id = null, bool replaceAll = false) {
        var combine = source == DriverSources.Variable && kind == slot.Kind ? DriverCombine.Override : DriverMath.DefaultCombine(slot.Kind, kind);
        if (!replaceAll && replace < 0 && HasLayers(slot) && id.HasValue && slot.Kind == DriverValueKind.Number)
            combine = DriverCombine.Add;
        var driver = new ValueDriver(slot.Id, source, combine, id.HasValue && combine == DriverCombine.Add ? 1 : DriverMath.DefaultAmount(combine, slot),
            Smoothing: id.HasValue ? 0 : .15, VariableId: id,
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
        if (_slots.Count == 1) {
            VariableDrag.Changed -= OnDragChanged;
            StopListening(this);
        }
        if (_field != null) {
            _field.PointerEntered -= OnFieldHover;
            _field.PointerExited -= OnFieldHover;
            StopListening(_field);
        }
    }
}
