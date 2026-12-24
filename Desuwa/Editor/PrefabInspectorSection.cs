using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Services;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

/// <summary>
/// Inspector section shown when a single <see cref="PrefabElement"/> is selected:
/// displays prefab metadata, quick actions (edit / unpack / promote), and editable
/// overrides for the prefab's exposed local variables.
/// </summary>
internal sealed class PrefabInspectorSection : StackPanel, IDisposable {
    readonly PrefabElement _element;
    readonly EditorWorkspace _workspace;
    readonly SceneSurface _surface;
    readonly IPrefabResolver? _resolver;
    readonly PrefabActions? _actions;
    readonly Window _owner;
    readonly List<Action> _cleanup = [];

    internal PrefabInspectorSection(
        PrefabElement element,
        EditorWorkspace workspace,
        SceneSurface surface,
        IPrefabResolver? resolver,
        PrefabActions? actions,
        Window owner) {
        _element = element;
        _workspace = workspace;
        _surface = surface;
        _resolver = resolver;
        _actions = actions;
        _owner = owner;
        Spacing = 10;

        _element.PropertyChanged += OnElementChanged;
        if (_resolver != null)
            _resolver.PrefabChanged += OnPrefabChanged;

        Rebuild();
    }

    void OnElementChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(PrefabElement.PrefabId) or nameof(PrefabElement.Overrides))
            Rebuild();
    }

    void OnPrefabChanged(Guid id) {
        if (id == _element.PrefabId)
            Rebuild();
    }

    void ClearBody() {
        foreach (var c in _cleanup)
            c();
        _cleanup.Clear();
        Children.Clear();
    }

    void Rebuild() {
        ClearBody();
        var info = _resolver?.Describe(_element.PrefabId);
        var doc = _resolver?.Resolve(_element.PrefabId);

        // Info card
        var sourceLabel = info?.Source switch {
            PrefabSource.SceneBundle => "当前壁纸素材集",
            PrefabSource.GlobalLibrary => "我的预置库",
            _ => "未找到预置"
        };
        var titleText = info?.Name ?? "缺失预置";

        var infoHeader = new StackPanel {
            Spacing = 2,
            Children = {
                new TextBlock { Text = titleText, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = sourceLabel, FontSize = 11, Opacity = 0.72 }
            }
        };

        var actionRow = new WrapPanel { Orientation = Orientation.Horizontal };
        Button MakeAction(string text, FluentGlyph icon, bool enabled, Action click) {
            var btn = new Button {
                Padding = new Thickness(8, 4),
                Margin = new Thickness(0, 6, 6, 0),
                IsEnabled = enabled,
                Content = new StackPanel {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children = {
                        new FluentIcon { Icon = icon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            btn.Click += (_, _) => click();
            return btn;
        }

        if (_actions != null) {
            actionRow.Children.Add(MakeAction("编辑预置", FluentGlyph.Edit, _actions.CanEditPrefab([_element]),
                () => _actions.EditPrefab(_element)));
            actionRow.Children.Add(MakeAction("解包", FluentGlyph.BoxArrowUp, _actions.CanUnpack([_element]),
                () => _actions.Unpack(_element)));
            if (info?.Source == PrefabSource.SceneBundle) {
                actionRow.Children.Add(MakeAction("保存到我的预置库", FluentGlyph.Save, true,
                    () => _ = _actions.PromoteToGlobalAsync(_element, _owner)));
            }
        }

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { infoHeader, actionRow } }
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        Children.Add(card);

        if (doc == null)
            return;

        var exposed = doc.Content.Variables.Where(v => v.IsExposed).ToArray();
        if (exposed.Length == 0) {
            var hint = new TextBlock {
                Text = "此预置未暴露任何参数。点击「编辑预置」并在变量窗口右键暴露变量。",
                FontSize = 12,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap
            };
            Children.Add(hint);
            return;
        }

        var groups = exposed.ToLookup(v => {
            int split = v.Name.LastIndexOf('/');
            return split > 0 && split < v.Name.Length - 1 ? v.Name[..split].Trim() : string.Empty;
        });
        bool showUngroupedTitle = groups.Count > 1;

        foreach (var group in groups) {
            var title = group.Key.Length == 0 ? (showUngroupedTitle ? "未分组" : string.Empty) : group.Key;
            if (title.Length > 0) {
                var heading = new TextBlock {
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                heading.Bind(TextBlock.ForegroundProperty, heading.GetResourceObservable("TextFillColorSecondaryBrush"));
                Children.Add(heading);
            }
            foreach (var variable in group)
                Children.Add(BuildVariableCard(variable));
        }
    }

    Border BuildVariableCard(SceneVariable variable) {
        int split = variable.Name.LastIndexOf('/');
        var displayName = split > 0 && split < variable.Name.Length - 1 ? variable.Name[(split + 1)..].Trim() : variable.Name;
        bool hasDrivers = variable.Drivers.Get(SceneVariable.ValueTarget).Exists(static d => d.IsEnabled);
        bool isOverridden = _element.Overrides.TryGetValue(variable.Id, out var ov) && ov.Kind == variable.Kind;
        var current = isOverridden ? ov : variable.Value;

        var label = new TextBlock {
            Text = displayName,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, string.IsNullOrEmpty(variable.Unit) ? variable.Name : $"{variable.Name}（{variable.Unit}）");

        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (hasDrivers) {
            var fx = new Border {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "fx", FontSize = 10, FontWeight = FontWeight.SemiBold, FontStyle = FontStyle.Italic }
            };
            fx.Bind(Border.BackgroundProperty, fx.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            ToolTip.SetTip(fx, "此参数受预置内部驱动器控制，修改的是其基础值");
            trailing.Children.Add(fx);
        }

        // Fixed 22x22 slot so showing/hiding reset never shifts card height.
        var resetButton = new Button {
            Content = new FluentIcon { Icon = FluentGlyph.ArrowReset, FontSize = 12 },
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Opacity = isOverridden ? 1 : 0,
            IsHitTestVisible = isOverridden,
            IsEnabled = isOverridden,
            Focusable = isOverridden,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(resetButton, "恢复预置默认值");
        AutomationProperties.SetName(resetButton, $"恢复 {displayName} 为预置默认值");
        resetButton.Click += (_, _) => {
            _workspace.Checkpoint();
            _element.RemoveOverride(variable.Id);
            _workspace.Checkpoint();
        };
        trailing.Children.Add(resetButton);

        var editor = CreateEditor(variable, current);
        var slot = PrefabElement.CreateSlotForVariable(_element, variable);
        var driverButton = new DriverSlotButton(_element, [slot], _surface, _workspace, isInline: true);
        driverButton.AttachField(editor);
        _cleanup.Add(driverButton.Dispose);
        trailing.Children.Add(driverButton);

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, MinHeight = 22 };
        Grid.SetColumn(trailing, 1);
        headerRow.Children.Add(label);
        headerRow.Children.Add(trailing);

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 6, Children = { headerRow, editor } }
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        return card;
    }

    Control CreateEditor(SceneVariable variable, DriverValue current) {
        void Commit(DriverValue value) {
            if (variable.Clamp && value.Kind is DriverValueKind.Number or DriverValueKind.Vector2)
                value = value.Clamp(variable.Min, variable.Max);
            if (value == variable.Value) {
                if (_element.Overrides.ContainsKey(variable.Id))
                    _element.RemoveOverride(variable.Id);
            } else {
                _element.SetOverride(variable.Id, value);
            }
        }

        switch (variable.Kind) {
            case DriverValueKind.Vector2: {
                var pair = new VectorField(
                    variable.Clamp ? variable.Min : double.NegativeInfinity,
                    variable.Clamp ? variable.Max : double.PositiveInfinity,
                    .1, variable.DisplayScale) { Value = current.AsVector() };
                pair.Edited += v => Commit(DriverValue.FromVector(v));
                return pair;
            }
            case DriverValueKind.Bool: {
                var toggle = new ToggleSwitch { MinWidth = 0, OnContent = "开", OffContent = "关", IsChecked = current.AsBool() };
                toggle.IsCheckedChanged += (_, _) => Commit(DriverValue.FromBool(toggle.IsChecked == true));
                return toggle;
            }
            case DriverValueKind.Color: {
                bool updating = false;
                var color = current.AsColor();
                var picker = new ColorPicker {
                    Color = color,
                    IsAlphaEnabled = true,
                    IsAlphaVisible = true,
                    IsHexInputVisible = true,
                    HexInputAlphaPosition = AlphaComponentPosition.Leading,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0
                };
                var hex = new TextBox {
                    Text = DriverValue.FormatColor(color),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(8, 0),
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                picker.ColorChanged += (_, e) => {
                    if (updating) return;
                    updating = true;
                    try {
                        hex.Text = DriverValue.FormatColor(e.NewColor);
                        Commit(DriverValue.FromColor(e.NewColor));
                    } finally { updating = false; }
                };
                void CommitHex() {
                    if (updating || !Color.TryParse(hex.Text, out var parsed)) return;
                    updating = true;
                    try {
                        picker.Color = parsed;
                        Commit(DriverValue.FromColor(parsed));
                    } finally { updating = false; }
                }
                hex.LostFocus += (_, _) => CommitHex();
                hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), ColumnSpacing = 6 };
                Grid.SetColumn(hex, 1);
                row.Children.Add(picker);
                row.Children.Add(hex);
                return row;
            }
            case DriverValueKind.String: {
                var box = new TextBox { Text = current.AsString(), PlaceholderText = "文本值", MinWidth = 0 };
                box.TextChanging += (_, _) => Commit(DriverValue.FromString(box.Text));
                return box;
            }
            default: {
                bool clamped = variable.Clamp && double.IsFinite(variable.Min) && double.IsFinite(variable.Max) && variable.Max > variable.Min;
                var number = new ScrubNumber {
                    Minimum = clamped ? variable.Min * variable.DisplayScale : double.NegativeInfinity,
                    Maximum = clamped ? variable.Max * variable.DisplayScale : double.PositiveInfinity,
                    SmallChange = 0.1,
                    LargeChange = 1,
                    DragStep = 0.1,
                    Format = "0.###",
                    ShowFill = clamped && (variable.Max - variable.Min) * variable.DisplayScale <= 1000,
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Value = current.AsNumber() * variable.DisplayScale
                };
                number.ValueChanged += (_, e) => Commit(DriverValue.FromNumber(e.NewValue / variable.DisplayScale));
                return number;
            }
        }
    }

    public void Dispose() {
        _element.PropertyChanged -= OnElementChanged;
        if (_resolver != null)
            _resolver.PrefabChanged -= OnPrefabChanged;
        ClearBody();
    }
}
