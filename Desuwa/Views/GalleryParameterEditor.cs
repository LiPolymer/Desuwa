using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.ViewModels;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Views;

/// <summary>
/// Renders editable controls for a wallpaper's exposed scene variables inside the gallery detail pane.
/// </summary>
public sealed class GalleryParameterEditor : StackPanel {
    GalleryViewModel? _gallery;
    ScenePresetItemViewModel? _preset;
    readonly List<Action> _cleanup = [];

    public GalleryParameterEditor() => Spacing = 10;

    internal void Bind(GalleryViewModel? gallery, ScenePresetItemViewModel? preset) {
        if (ReferenceEquals(_gallery, gallery) && ReferenceEquals(_preset, preset))
            return;

        if (_preset != null)
            _preset.ParametersChanged -= Rebuild;
        _gallery = gallery;
        _preset = preset;
        if (_preset != null)
            _preset.ParametersChanged += Rebuild;

        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        if (_preset != null)
            _preset.ParametersChanged -= Rebuild;
        ClearRows();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (_preset != null) {
            _preset.ParametersChanged -= Rebuild;
            _preset.ParametersChanged += Rebuild;
        }
        Rebuild();
    }

    void ClearRows() {
        foreach (var dispose in _cleanup)
            dispose();
        _cleanup.Clear();
        Children.Clear();
    }

    void Rebuild() {
        ClearRows();
        if (_gallery == null || _preset == null || !_preset.HasExposedParameters)
            return;

        foreach (var group in _preset.ParameterGroups) {
            var itemsHost = new StackPanel {
                Spacing = 8,
                IsVisible = group.IsExpanded
            };
            foreach (var item in group.Items)
                itemsHost.Children.Add(BuildItemCard(_gallery, _preset, item));

            if (!group.HasGroupTitle) {
                Children.Add(itemsHost);
                continue;
            }

            var chevron = new FluentIcon {
                Icon = group.IsExpanded ? FluentGlyph.ChevronDown : FluentGlyph.ChevronRight,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            chevron.Bind(FluentIcon.ForegroundProperty, chevron.GetResourceObservable("TextFillColorSecondaryBrush"));
            var title = new TextBlock {
                Text = group.GroupName,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("TextFillColorSecondaryBrush"));
            var count = new TextBlock {
                Text = group.Items.Count.ToString(),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            count.Bind(TextBlock.ForegroundProperty, count.GetResourceObservable("TextFillColorTertiaryBrush"));

            var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
            Grid.SetColumn(title, 1);
            Grid.SetColumn(count, 2);
            headerGrid.Children.Add(chevron);
            headerGrid.Children.Add(title);
            headerGrid.Children.Add(count);

            var toggle = new Button {
                Content = headerGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 2),
                MinHeight = 24
            };
            toggle.Click += (_, _) => {
                group.IsExpanded = !group.IsExpanded;
                itemsHost.IsVisible = group.IsExpanded;
                chevron.Icon = group.IsExpanded ? FluentGlyph.ChevronDown : FluentGlyph.ChevronRight;
            };

            Children.Add(new StackPanel {
                Spacing = 6,
                Children = { toggle, itemsHost }
            });
        }
    }

    Border BuildItemCard(GalleryViewModel gallery, ScenePresetItemViewModel preset, ExposedParameterItemViewModel item) {
        var label = new TextBlock {
            Text = item.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, string.IsNullOrEmpty(item.Unit) ? item.FullName : $"{item.FullName}（{item.Unit}）");

        var trailing = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (item.HasDrivers) {
            var fxBadge = new Border {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock {
                    Text = "fx",
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    FontStyle = FontStyle.Italic
                }
            };
            fxBadge.Bind(Border.BackgroundProperty, fxBadge.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            ToolTip.SetTip(fxBadge, "此参数受动态驱动器控制，修改的是其基础值");
            trailing.Children.Add(fxBadge);
        }

        // Always keep the button measured so toggling override state never shifts card height.
        var resetButton = new Button {
            Content = new FluentIcon { Icon = FluentGlyph.ArrowReset, FontSize = 12 },
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Opacity = item.IsOverridden ? 1 : 0,
            IsHitTestVisible = item.IsOverridden,
            IsEnabled = item.IsOverridden,
            Focusable = item.IsOverridden,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(resetButton, "恢复默认值");
        AutomationProperties.SetName(resetButton, $"恢复 {item.DisplayName} 为默认值");
        resetButton.Click += (_, _) => gallery.ResetExposedParameter(preset, item);
        trailing.Children.Add(resetButton);

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, MinHeight = 22 };
        Grid.SetColumn(trailing, 1);
        headerRow.Children.Add(label);
        headerRow.Children.Add(trailing);

        var (editor, sync) = CreateEditor(gallery, preset, item);

        void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ExposedParameterItemViewModel.IsOverridden)) {
                resetButton.Opacity = item.IsOverridden ? 1 : 0;
                resetButton.IsHitTestVisible = item.IsOverridden;
                resetButton.IsEnabled = item.IsOverridden;
                resetButton.Focusable = item.IsOverridden;
            } else if (e.PropertyName == nameof(ExposedParameterItemViewModel.EffectiveValue)) {
                sync(item.EffectiveValue);
            }
        }
        item.PropertyChanged += OnItemChanged;
        _cleanup.Add(() => item.PropertyChanged -= OnItemChanged);

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel {
                Spacing = 6,
                Children = { headerRow, editor }
            }
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        return card;
    }

    static (Control Editor, Action<DriverValue> Sync) CreateEditor(
        GalleryViewModel gallery,
        ScenePresetItemViewModel preset,
        ExposedParameterItemViewModel item) {
        bool updating = false;
        void Commit(DriverValue value) {
            if (!updating)
                gallery.SetExposedParameterValue(preset, item, value);
        }

        switch (item.Kind) {
            case DriverValueKind.Vector2: {
                var pair = new VectorField(
                    item.Clamp ? item.Min : double.NegativeInfinity,
                    item.Clamp ? item.Max : double.PositiveInfinity,
                    .1, item.DisplayScale) {
                    Value = item.EffectiveValue.AsVector()
                };
                pair.Edited += v => Commit(DriverValue.FromVector(v));
                return (pair, value => {
                    updating = true;
                    try { pair.Value = value.AsVector(); } finally { updating = false; }
                });
            }
            case DriverValueKind.Bool: {
                var toggle = new ToggleSwitch {
                    MinWidth = 0,
                    OnContent = "开",
                    OffContent = "关",
                    IsChecked = item.EffectiveValue.AsBool()
                };
                toggle.IsCheckedChanged += (_, _) => Commit(DriverValue.FromBool(toggle.IsChecked == true));
                return (toggle, value => {
                    updating = true;
                    try { toggle.IsChecked = value.AsBool(); } finally { updating = false; }
                });
            }
            case DriverValueKind.Color: {
                var current = item.EffectiveValue.AsColor();
                var picker = new ColorPicker {
                    Color = current,
                    IsAlphaEnabled = true,
                    IsAlphaVisible = true,
                    IsHexInputVisible = true,
                    HexInputAlphaPosition = AlphaComponentPosition.Leading,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0
                };
                var hex = new TextBox {
                    Text = DriverValue.FormatColor(current),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(8, 0),
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                ToolTip.SetTip(hex, "#RRGGBB 或 #AARRGGBB（透明度在前）");
                picker.ColorChanged += (_, e) => {
                    if (updating) return;
                    updating = true;
                    try {
                        hex.Text = DriverValue.FormatColor(e.NewColor);
                        gallery.SetExposedParameterValue(preset, item, DriverValue.FromColor(e.NewColor));
                    } finally {
                        updating = false;
                    }
                };
                void CommitHex() {
                    if (updating) return;
                    if (Color.TryParse(hex.Text, out var parsed)) {
                        updating = true;
                        try {
                            picker.Color = parsed;
                            gallery.SetExposedParameterValue(preset, item, DriverValue.FromColor(parsed));
                        } finally {
                            updating = false;
                        }
                    } else {
                        hex.Text = DriverValue.FormatColor(item.EffectiveValue.AsColor());
                    }
                }
                hex.LostFocus += (_, _) => CommitHex();
                hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), ColumnSpacing = 6 };
                Grid.SetColumn(hex, 1);
                row.Children.Add(picker);
                row.Children.Add(hex);
                return (row, value => {
                    updating = true;
                    try {
                        var c = value.AsColor();
                        picker.Color = c;
                        hex.Text = DriverValue.FormatColor(c);
                    } finally {
                        updating = false;
                    }
                });
            }
            case DriverValueKind.String: {
                var box = new TextBox {
                    Text = item.EffectiveValue.AsString(),
                    PlaceholderText = "文本值",
                    MinWidth = 0
                };
                box.TextChanging += (_, _) => Commit(DriverValue.FromString(box.Text));
                return (box, value => {
                    if (box.Text == value.AsString()) return;
                    updating = true;
                    try { box.Text = value.AsString(); } finally { updating = false; }
                });
            }
            default: {
                bool clamped = item.Clamp && double.IsFinite(item.Min) && double.IsFinite(item.Max) && item.Max > item.Min;
                var number = new ScrubNumber {
                    Minimum = clamped ? item.Min * item.DisplayScale : double.NegativeInfinity,
                    Maximum = clamped ? item.Max * item.DisplayScale : double.PositiveInfinity,
                    SmallChange = 0.1,
                    LargeChange = 1,
                    DragStep = 0.1,
                    Format = "0.###",
                    ShowFill = clamped && (item.Max - item.Min) * item.DisplayScale <= 1000,
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Value = item.EffectiveValue.AsNumber() * item.DisplayScale
                };
                number.ValueChanged += (_, e) => Commit(DriverValue.FromNumber(e.NewValue / item.DisplayScale));
                return (number, value => {
                    updating = true;
                    try { number.Value = value.AsNumber() * item.DisplayScale; } finally { updating = false; }
                });
            }
        }
    }
}
