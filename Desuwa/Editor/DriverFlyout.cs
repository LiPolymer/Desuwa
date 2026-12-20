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

/// <summary>
/// Unified compact f(x) button and flyout shared by auto-mounted Inspector/ModifierCard
/// headers, optional inline field buttons, and VariablesWindow rows.
/// </summary>
internal sealed class DriverSlotButton : Button, IDisposable {
    readonly IDrivable _model;
    readonly IReadOnlyList<DriverSlot> _slots;
    readonly SceneSurface _surface;
    readonly SceneDocument _document;
    readonly bool _allowHostSources;
    readonly bool _showBadgeCount;
    readonly bool _isInline;
    readonly Action<SceneVariable>? _onQuickCreateVariable;
    readonly Flyout _flyout;
    readonly StackPanel _panel = new() { Spacing = 10, Width = 286 };
    readonly ScrollViewer _scroll;
    readonly FluentIcon _icon = new() { Icon = FluentGlyph.MathFormula, FontSize = 14 };
    readonly TextBlock _badge = new() { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _content = new() { Spacing = 4, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

    bool _refreshing;
    bool _flyoutEventsAttached;
    bool _disposed;
    string _signature = string.Empty;
    readonly List<RowEditor> _editors = [];

    internal DriverSlotButton(
        IDrivable model,
        IReadOnlyList<DriverSlot> slots,
        SceneSurface surface,
        bool allowHostSources = true,
        bool showBadgeCount = false,
        bool isInline = false,
        Action<SceneVariable>? onQuickCreateVariable = null) {
        _model = model;
        _slots = slots;
        _surface = surface;
        _document = surface.Document;
        _allowHostSources = allowHostSources;
        _showBadgeCount = showBadgeCount;
        _isInline = isInline;
        _onQuickCreateVariable = onQuickCreateVariable;

        Height = isInline ? 32 : 28;
        Width = showBadgeCount ? double.NaN : (isInline ? 24 : 28);
        MinWidth = isInline ? 24 : 28;
        MinHeight = 0;
        Padding = showBadgeCount ? new Thickness(6, 0) : new Thickness(0);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(4);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        _content.Children.Add(_icon);
        if (showBadgeCount) {
            _badge.IsVisible = false;
            _content.Children.Add(_badge);
        }
        Content = _content;

        var label = slots.Count == 1 ? slots[0].Label : "属性";
        AutomationProperties.SetName(this, $"{label} 动态驱动");

        _scroll = new ScrollViewer {
            MaxHeight = 380,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _panel
        };
        _flyout = new Flyout {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = _scroll
        };
        _flyout.Opening += OnFlyoutOpening;
        _flyout.Closed += OnFlyoutClosed;
        Flyout = _flyout;

        if (model is INotifyPropertyChanged notify)
            notify.PropertyChanged += OnModelChanged;
        ActualThemeVariantChanged += (_, _) => UpdateAppearance();
        UpdateAppearance();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateAppearance();
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (_disposed || e.PropertyName != nameof(IDrivable.Drivers))
            return;
        UpdateAppearance();
        if (_flyout.IsOpen)
            RebuildIfNeeded(force: false);
    }

    void OnVariablesChanged(object? sender, NotifyCollectionChangedEventArgs e) {
        if (_disposed || !_flyout.IsOpen)
            return;
        RebuildIfNeeded(force: true);
    }

    void OnFlyoutOpening(object? sender, EventArgs e) {
        if (_disposed)
            return;
        if (!_flyoutEventsAttached) {
            _flyoutEventsAttached = true;
            _document.Variables.CollectionChanged += OnVariablesChanged;
        }
        RebuildIfNeeded(force: true);
    }

    void OnFlyoutClosed(object? sender, EventArgs e) {
        if (_flyoutEventsAttached) {
            _flyoutEventsAttached = false;
            _document.Variables.CollectionChanged -= OnVariablesChanged;
        }
    }

    IReadOnlySet<string> SlotIdSet() => _slots.Select(static s => s.Id).ToHashSet(StringComparer.Ordinal);

    int MatchingCount() {
        var ids = SlotIdSet();
        return _model.Drivers.Count(d => ids.Contains(d.Target));
    }

    void UpdateAppearance() {
        int count = MatchingCount();
        bool active = count > 0;
        if (active) {
            if (this.TryFindResource("AccentTextFillColorPrimaryBrush", ActualThemeVariant, out var fg) && fg is IBrush fgBrush)
                Foreground = fgBrush;
            if (this.TryFindResource("AccentFillColorDefaultBrush", ActualThemeVariant, out var border) && border is IBrush borderBrush)
                BorderBrush = borderBrush;
            if (_showBadgeCount) {
                _badge.Text = count.ToString();
                _badge.IsVisible = true;
            }
            var summary = string.Join("、", _model.Drivers
                .Where(d => _slots.Any(s => s.Id == d.Target))
                .Select(DescribeDriver));
            ToolTip.SetTip(this, $"已绑定 {count} 个驱动（{summary}）");
        } else {
            if (this.TryFindResource("TextFillColorSecondaryBrush", ActualThemeVariant, out var fg) && fg is IBrush fgBrush)
                Foreground = fgBrush;
            BorderBrush = Brushes.Transparent;
            Background = Brushes.Transparent;
            if (_showBadgeCount)
                _badge.IsVisible = false;
            ToolTip.SetTip(this, _slots.Count == 1
                ? $"{_slots[0].Label}：添加动态驱动或绑定变量"
                : "属性驱动与变量绑定");
        }
    }

    string DescribeDriver(ValueDriver d) {
        if (d.SourceId == DriverSources.Variable) {
            var v = _document.Variables.FirstOrDefault(x => x.Id == d.VariableId);
            return v != null ? $"@{v.Name}" : "变量已缺失";
        }
        return _surface.Registry.FindDriverSource(d.SourceId)?.Label ?? d.SourceId;
    }

    void RebuildIfNeeded(bool force) {
        var drivers = _model.Drivers;
        var slotIds = SlotIdSet();
        var matching = new List<(int Index, ValueDriver Driver)>();
        for (int i = 0; i < drivers.Count; i++) {
            if (slotIds.Contains(drivers[i].Target))
                matching.Add((i, drivers[i]));
        }

        string sig = string.Join("|", matching.Select(m =>
            $"{m.Index}:{m.Driver.Target}:{m.Driver.SourceId}:{(int)m.Driver.Combine}:{m.Driver.VariableId}"));

        if (!force && sig == _signature && _editors.Count == matching.Count) {
            _refreshing = true;
            try {
                for (int i = 0; i < matching.Count; i++)
                    _editors[i].Show(matching[i].Driver);
            } finally {
                _refreshing = false;
            }
            return;
        }

        _signature = sig;
        _editors.Clear();
        _panel.Children.Clear();
        _refreshing = true;
        try {
            foreach (var slot in _slots) {
                var slotRows = matching.Where(m => m.Driver.Target == slot.Id).ToList();
                _panel.Children.Add(BuildSlotSection(slot, slotRows));
            }
        } finally {
            _refreshing = false;
        }
    }

    Control BuildSlotSection(DriverSlot slot, List<(int Index, ValueDriver Driver)> rows) {
        var section = new StackPanel { Spacing = 6 };
        var addButton = new Button {
            Padding = new Thickness(8, 3),
            MinHeight = 0,
            Content = new StackPanel {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = {
                    new FluentIcon { Icon = FluentGlyph.Add, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "添加", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        addButton.Click += (_, _) => AddDriver(slot);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock {
            Text = slot.Label, FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        });
        title.Children.Add(new TextBlock {
            Text = DriverMath.KindLabel(slot.Kind), FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(title);
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);
        section.Children.Add(header);

        if (rows.Count == 0) {
            section.Children.Add(new TextBlock {
                Text = "静态值 · 点「添加」绑定信号源或变量",
                FontSize = 11, Opacity = 0.62, TextWrapping = TextWrapping.Wrap
            });
        } else {
            foreach (var (index, driver) in rows) {
                var editor = new RowEditor(this, slot, index, driver);
                _editors.Add(editor);
                section.Children.Add(editor.Root);
            }
        }
        return section;
    }

    List<DriverSourceDescriptor> AvailableSources(DriverSlot slot) {
        var list = new List<DriverSourceDescriptor>();
        foreach (var factory in _surface.Registry.DriverSources.Values) {
            var desc = factory.Descriptor;
            if (!_allowHostSources && desc.Scope == DriverSourceScope.Host)
                continue;
            if (desc.Id == DriverSources.Variable) {
                list.Add(desc);
                continue;
            }
            if (DriverMath.CompatibleCombines(slot.Kind, desc.OutputKind).Count > 0)
                list.Add(desc);
        }
        return list;
    }

    List<SceneVariable> CompatibleVariables(DriverSlot slot) {
        var selfVar = _model as SceneVariable;
        return _document.Variables.Where(v => {
            if (selfVar != null && _surface.WouldCreateVariableCycle(selfVar.Id, v.Id))
                return false;
            return DriverMath.CompatibleCombines(slot.Kind, v.Kind).Count > 0;
        }).ToList();
    }

    void AddDriver(DriverSlot slot) {
        if (_disposed)
            return;
        var sources = AvailableSources(slot);
        var defaultSource = slot.Kind == DriverValueKind.Number
            ? (sources.FirstOrDefault(s => s.Id == DriverSources.Wave) ?? sources.FirstOrDefault())
            : (sources.FirstOrDefault(s => s.Id == DriverSources.Variable && CompatibleVariables(slot).Count > 0)
               ?? sources.FirstOrDefault(s => s.Id != DriverSources.Variable)
               ?? sources.FirstOrDefault());
        if (defaultSource == null)
            return;

        Guid? varId = null;
        var sourceKind = defaultSource.OutputKind;
        if (defaultSource.Id == DriverSources.Variable) {
            var match = CompatibleVariables(slot).FirstOrDefault();
            if (match != null) {
                varId = match.Id;
                sourceKind = match.Kind;
            }
        }
        var combine = DriverMath.DefaultCombine(slot.Kind, sourceKind);
        double amount = DriverMath.DefaultAmount(combine, slot);
        var added = new ValueDriver(slot.Id, defaultSource.Id, combine, amount,
            PeriodSeconds: 4, PhaseOffset: 0, Smoothing: 0.15, VariableId: varId,
            ColorValue: combine == DriverCombine.Lerp ? Colors.DeepSkyBlue : null,
            TextValue: combine == DriverCombine.Select ? string.Empty : null);
        _model.Drivers = _model.Drivers.Add(added);
    }

    void UpdateDriver(int index, Func<ValueDriver, ValueDriver> change) {
        if (_refreshing || _disposed)
            return;
        var current = _model.Drivers;
        if (index < 0 || index >= current.Count)
            return;
        var next = change(current[index]);
        if (next != current[index])
            _model.Drivers = current.SetItem(index, next);
    }

    void RemoveDriver(int index) {
        if (_disposed)
            return;
        var current = _model.Drivers;
        if (index < 0 || index >= current.Count)
            return;
        _model.Drivers = current.RemoveAt(index);
    }

    SceneVariable QuickCreateVariable(DriverSlot slot, int driverIndex) {
        var variable = new SceneVariable {
            Name = $"变量 {_document.Variables.Count + 1}",
            Kind = slot.Kind,
            Value = DriverValue.DefaultFor(slot.Kind),
            Unit = slot.Unit
        };
        _document.Variables.Add(variable);
        _onQuickCreateVariable?.Invoke(variable);
        UpdateDriver(driverIndex, d => d with {
            SourceId = DriverSources.Variable,
            VariableId = variable.Id,
            Combine = DriverMath.DefaultCombine(slot.Kind, variable.Kind)
        });
        return variable;
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        _flyout.Hide();
        _flyout.Opening -= OnFlyoutOpening;
        _flyout.Closed -= OnFlyoutClosed;
        if (_flyoutEventsAttached) {
            _flyoutEventsAttached = false;
            _document.Variables.CollectionChanged -= OnVariablesChanged;
        }
        if (_model is INotifyPropertyChanged notify)
            notify.PropertyChanged -= OnModelChanged;
    }

    sealed class RowEditor {
        readonly DriverSlotButton _owner;
        readonly DriverSlot _slot;
        readonly int _index;
        readonly List<DriverSourceDescriptor> _sources;
        readonly List<SceneVariable> _variables;
        readonly ComboBox _sourceBox;
        readonly ComboBox? _variableBox;
        readonly ComboBox _combineBox;
        readonly IReadOnlyList<DriverCombine> _combines;
        readonly NumericUpDown? _amount;
        readonly NumericUpDown? _period;
        readonly NumericUpDown? _phase;
        readonly NumericUpDown? _smoothing;
        readonly TextBox? _colorBox;
        readonly Border? _colorSwatch;
        readonly TextBox? _textBox;
        readonly TextBlock? _missingBadge;

        internal Border Root { get; }

        internal RowEditor(DriverSlotButton owner, DriverSlot slot, int index, ValueDriver driver) {
            _owner = owner;
            _slot = slot;
            _index = index;
            _sources = owner.AvailableSources(slot);
            _variables = owner.CompatibleVariables(slot);

            var stack = new StackPanel { Spacing = 6 };

            _sourceBox = new ComboBox {
                ItemsSource = _sources.Select(s => s.Label).ToList(),
                SelectedIndex = _sources.FindIndex(s => s.Id == driver.SourceId),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0
            };
            _sourceBox.SelectionChanged += (_, _) => {
                if (_sourceBox.SelectedIndex < 0)
                    return;
                var picked = _sources[_sourceBox.SelectedIndex];
                Guid? nextVar = picked.Id == DriverSources.Variable
                    ? (_variables.FirstOrDefault()?.Id)
                    : null;
                var sourceKind = picked.Id == DriverSources.Variable && nextVar is { } id
                    ? (_variables.FirstOrDefault(v => v.Id == id)?.Kind ?? slot.Kind)
                    : picked.OutputKind;
                var nextCombine = DriverMath.DefaultCombine(slot.Kind, sourceKind);
                _owner.UpdateDriver(_index, d => d with {
                    SourceId = picked.Id,
                    VariableId = nextVar,
                    Combine = nextCombine,
                    Amount = DriverMath.DefaultAmount(nextCombine, slot),
                    ColorValue = nextCombine == DriverCombine.Lerp ? (d.ColorValue ?? Colors.DeepSkyBlue) : d.ColorValue,
                    TextValue = nextCombine == DriverCombine.Select ? (d.TextValue ?? string.Empty) : d.TextValue
                });
            };

            var remove = new Button {
                Width = 26, Height = 26, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new FluentIcon { Icon = FluentGlyph.Dismiss, FontSize = 12 }
            };
            ToolTip.SetTip(remove, "移除此驱动");
            remove.Click += (_, _) => _owner.RemoveDriver(_index);

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            Grid.SetColumn(remove, 1);
            top.Children.Add(_sourceBox);
            top.Children.Add(remove);
            stack.Children.Add(top);

            var desc = owner._surface.Registry.FindDriverSource(driver.SourceId);
            var sourceKindCurrent = desc?.OutputKind ?? DriverValueKind.Number;

            if (driver.SourceId == DriverSources.Variable) {
                var selectedVar = driver.VariableId is { } vid
                    ? owner._document.Variables.FirstOrDefault(v => v.Id == vid)
                    : null;
                if (selectedVar != null)
                    sourceKindCurrent = selectedVar.Kind;
                else if (driver.VariableId != null) {
                    _missingBadge = new TextBlock {
                        Text = "⚠ 变量已缺失（当前保留原值）",
                        FontSize = 11,
                        Foreground = Brushes.OrangeRed,
                        TextWrapping = TextWrapping.Wrap
                    };
                    stack.Children.Add(_missingBadge);
                }

                var varRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
                _variableBox = new ComboBox {
                    ItemsSource = _variables.Select(v => $"{v.Name} ({DriverMath.KindLabel(v.Kind)})").ToList(),
                    SelectedIndex = selectedVar != null ? _variables.FindIndex(v => v.Id == selectedVar.Id) : -1,
                    PlaceholderText = _variables.Count == 0 ? "无可用变量" : "选择变量",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0
                };
                _variableBox.SelectionChanged += (_, _) => {
                    if (_variableBox.SelectedIndex < 0 || _variableBox.SelectedIndex >= _variables.Count)
                        return;
                    var picked = _variables[_variableBox.SelectedIndex];
                    var combines = DriverMath.CompatibleCombines(slot.Kind, picked.Kind);
                    _owner.UpdateDriver(_index, d => d with {
                        VariableId = picked.Id,
                        Combine = combines.Contains(d.Combine) ? d.Combine : DriverMath.DefaultCombine(slot.Kind, picked.Kind)
                    });
                };

                var quickAdd = new Button {
                    Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Content = new FluentIcon { Icon = FluentGlyph.Add, FontSize = 12 }
                };
                ToolTip.SetTip(quickAdd, "新建同类型变量并绑定");
                quickAdd.Click += (_, _) => _owner.QuickCreateVariable(slot, _index);

                Grid.SetColumn(quickAdd, 1);
                varRow.Children.Add(_variableBox);
                varRow.Children.Add(quickAdd);
                stack.Children.Add(varRow);
            }

            _combines = DriverMath.CompatibleCombines(slot.Kind, sourceKindCurrent);
            if (_combines.Count == 0)
                _combines = [driver.Combine];

            _combineBox = new ComboBox {
                ItemsSource = _combines.Select(DriverMath.CombineLabel).ToList(),
                SelectedIndex = Math.Max(0, _combines.ToList().IndexOf(driver.Combine)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0
            };
            _combineBox.SelectionChanged += (_, _) => {
                if (_combineBox.SelectedIndex < 0)
                    return;
                var next = _combines[_combineBox.SelectedIndex];
                _owner.UpdateDriver(_index, d => d.Combine == next
                    ? d
                    : d with {
                        Combine = next,
                        Amount = DriverMath.DefaultAmount(next, slot),
                        ColorValue = next == DriverCombine.Lerp ? (d.ColorValue ?? Colors.DeepSkyBlue) : d.ColorValue,
                        TextValue = next == DriverCombine.Select ? (d.TextValue ?? string.Empty) : d.TextValue
                    });
            };
            stack.Children.Add(LabeledRow("合成", _combineBox));

            if (driver.Combine is DriverCombine.Add or DriverCombine.Multiply or DriverCombine.Threshold or DriverCombine.Lerp or DriverCombine.Select) {
                bool isScaledAdd = slot.Kind == DriverValueKind.Number && driver.Combine == DriverCombine.Add;
                double scale = isScaledAdd ? slot.DisplayScale : 1;
                string amountLabel = driver.Combine switch {
                    DriverCombine.Multiply => "倍率",
                    DriverCombine.Threshold => "阈值",
                    DriverCombine.Lerp => "混合系数",
                    DriverCombine.Select => "触发阈值",
                    _ => string.IsNullOrEmpty(slot.Unit) ? "幅度" : $"幅度 ({slot.Unit})"
                };
                _amount = new NumericUpDown {
                    Minimum = (decimal)(driver.Combine == DriverCombine.Add ? slot.MinAmount : -100),
                    Maximum = (decimal)(driver.Combine == DriverCombine.Add ? slot.MaxAmount : 100),
                    Increment = (decimal)(driver.Combine == DriverCombine.Add ? slot.SmallChange : 0.1),
                    FormatString = driver.Combine == DriverCombine.Add ? slot.Format : "0.##",
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                _amount.ValueChanged += (_, e) => {
                    if (e.NewValue is { } val)
                        _owner.UpdateDriver(_index, d => d with { Amount = (double)val / scale });
                };
                stack.Children.Add(LabeledRow(amountLabel, _amount));
            }

            if (driver.Combine == DriverCombine.Lerp) {
                _colorSwatch = new Border {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(64, 128, 128, 128))
                };
                _colorBox = new TextBox { PlaceholderText = "#FF4080FF", HorizontalAlignment = HorizontalAlignment.Stretch };
                _colorBox.LostFocus += (_, _) => CommitColor();
                _colorBox.KeyDown += (_, e) => {
                    if (e.Key == Avalonia.Input.Key.Enter)
                        CommitColor();
                };
                var colorRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
                Grid.SetColumn(_colorBox, 1);
                colorRow.Children.Add(_colorSwatch);
                colorRow.Children.Add(_colorBox);
                stack.Children.Add(LabeledRow("目标色", colorRow));
            }

            if (driver.Combine == DriverCombine.Select) {
                _textBox = new TextBox { PlaceholderText = "触发时显示的文本", HorizontalAlignment = HorizontalAlignment.Stretch };
                _textBox.TextChanging += (_, _) =>
                    _owner.UpdateDriver(_index, d => d with { TextValue = _textBox.Text ?? string.Empty });
                stack.Children.Add(LabeledRow("目标文本", _textBox));
            }

            var parameters = desc?.Parameters ?? DriverSourceParams.None;
            if (parameters.HasFlag(DriverSourceParams.Period)) {
                _period = new NumericUpDown {
                    Minimum = (decimal)DriverMath.MinPeriod,
                    Maximum = (decimal)DriverMath.MaxPeriod,
                    Increment = 0.5m,
                    FormatString = "0.##",
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                _period.ValueChanged += (_, e) => {
                    if (e.NewValue is { } val)
                        _owner.UpdateDriver(_index, d => d with { PeriodSeconds = (double)val });
                };
                stack.Children.Add(LabeledRow("周期 (秒)", _period));
            }

            if (parameters.HasFlag(DriverSourceParams.Phase)) {
                _phase = new NumericUpDown {
                    Minimum = 0,
                    Maximum = (decimal)DriverMath.MaxPhase,
                    Increment = 15m,
                    FormatString = "0.#",
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                _phase.ValueChanged += (_, e) => {
                    if (e.NewValue is { } val)
                        _owner.UpdateDriver(_index, d => d with { PhaseOffset = (double)val });
                };
                stack.Children.Add(LabeledRow("相位 (°)", _phase));
            }

            if (parameters.HasFlag(DriverSourceParams.Smoothing) &&
                sourceKindCurrent is DriverValueKind.Number) {
                _smoothing = new NumericUpDown {
                    Minimum = 0,
                    Maximum = (decimal)DriverMath.MaxSmoothing,
                    Increment = 0.05m,
                    FormatString = "0.###",
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                _smoothing.ValueChanged += (_, e) => {
                    if (e.NewValue is { } val)
                        _owner.UpdateDriver(_index, d => d with { Smoothing = (double)val });
                };
                stack.Children.Add(LabeledRow("平滑 (秒)", _smoothing));
            }

            Root = new Border {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                Child = stack
            };
            Show(driver);
        }

        void CommitColor() {
            if (_colorBox == null)
                return;
            if (Color.TryParse(_colorBox.Text, out var color)) {
                _owner.UpdateDriver(_index, d => d with { ColorValue = color });
                if (_colorSwatch != null)
                    _colorSwatch.Background = new SolidColorBrush(color);
            }
        }

        internal void Show(ValueDriver driver) {
            if (_amount != null) {
                bool isScaledAdd = _slot.Kind == DriverValueKind.Number && driver.Combine == DriverCombine.Add;
                double display = driver.Amount * (isScaledAdd ? _slot.DisplayScale : 1);
                _amount.Value = (decimal)Math.Clamp(display, (double)_amount.Minimum, (double)_amount.Maximum);
            }
            if (_period != null)
                _period.Value = (decimal)Math.Clamp(driver.PeriodSeconds, DriverMath.MinPeriod, DriverMath.MaxPeriod);
            if (_phase != null)
                _phase.Value = (decimal)Math.Clamp(driver.PhaseOffset, 0, DriverMath.MaxPhase);
            if (_smoothing != null)
                _smoothing.Value = (decimal)Math.Clamp(driver.Smoothing, 0, DriverMath.MaxSmoothing);
            if (_colorBox != null) {
                var c = driver.ColorValue ?? Colors.DeepSkyBlue;
                _colorBox.Text = DriverValue.FormatColor(c);
                if (_colorSwatch != null)
                    _colorSwatch.Background = new SolidColorBrush(c);
            }
            if (_textBox != null)
                _textBox.Text = driver.TextValue ?? string.Empty;
        }

        static Grid LabeledRow(string label, Control control) {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*"), ColumnSpacing = 6 };
            grid.Children.Add(new TextBlock {
                Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85
            });
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            return grid;
        }
    }
}
