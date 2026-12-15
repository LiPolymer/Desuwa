using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Typography;

public sealed class TypographyInspector : UserControl, IInspector<TypographyElement> {
    static readonly TextAlignment[] Alignments = [
        TextAlignment.Left, TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify
    ];

    static readonly SegmentedOption[] AlignmentOptions = [
        new("左对齐", static () => new FASymbolIcon { Symbol = FASymbol.AlignLeft, FontSize = 16 }),
        new("居中", static () => new FASymbolIcon { Symbol = FASymbol.AlignCenter, FontSize = 16 }),
        new("右对齐", static () => new FASymbolIcon { Symbol = FASymbol.AlignRight, FontSize = 16 }),
        new("两端对齐", static () => new FASymbolIcon { Symbol = FASymbol.AlignJustified, FontSize = 16 })
    ];

    static readonly (string Label, string Token)[] Placeholders = [
        ("问候", "{greeting}"),
        ("日期", "{date:MM.dd}"),
        ("星期", "{weekday}"),
        ("时间", "{time:HH:mm}")
    ];

    readonly TextBox _text = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 76,
        MaxHeight = 160,
        PlaceholderText = "输入艺术字内容，支持 {time:HH:mm} 等占位符…"
    };
    readonly SegmentedChoice _alignment = new(AlignmentOptions);
    readonly ToggleSwitch _vertical = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _uppercase = new() { OnContent = "开", OffContent = "关" };
    readonly ToggleSwitch _wrapText = new() { OnContent = "开", OffContent = "关" };
    readonly FANumberBox _letterSpacing;
    readonly FANumberBox _lineHeight;
    readonly BrushEditor _fill = new() { ResolveSlot = static view => (view as TypographyView)?.FillSlot };
    readonly BrushEditor _stroke = new() { ResolveSlot = static view => (view as TypographyView)?.StrokeSlot };
    readonly FANumberBox _strokeThickness;

    TypographyElement? _target;
    bool _refreshing;

    TypographyElement? Editing => _refreshing ? null : _target;

    public TypographyInspector() {
        AutomationProperties.SetName(_text, "文本内容");
        AutomationProperties.SetName(_vertical, "竖排模式");
        AutomationProperties.SetName(_uppercase, "全大写");
        AutomationProperties.SetName(_wrapText, "自动换行");
        AutomationProperties.SetName(_fill, "填充覆盖画刷");
        AutomationProperties.SetName(_stroke, "描边画刷");

        _text.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Text = _text.Text ?? string.Empty;
        };

        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, token) in Placeholders) {
            var chip = new Button {
                Content = $"+ {label}",
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 12
            };
            ToolTip.SetTip(chip, $"插入 {token}");
            chip.Click += (_, _) => InsertToken(token);
            chips.Children.Add(chip);
        }

        _alignment.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < Alignments.Length)
                target.TextAlignment = Alignments[index];
        };

        _vertical.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Vertical = _vertical.IsChecked == true;
        };
        _uppercase.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Uppercase = _uppercase.IsChecked == true;
        };
        _wrapText.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.WrapText = _wrapText.IsChecked == true;
        };

        _letterSpacing = Number("字距（DIP）", TypographyElement.MinLetterSpacing, TypographyElement.MaxLetterSpacing,
            static (t, v) => t.LetterSpacing = v);
        _lineHeight = Number("行距（0=自动）", 0, TypographyElement.MaxLineHeight,
            static (t, v) => {
                if (v == 0 || v >= TypographyElement.MinLineHeight)
                    t.LineHeight = v;
            });

        _fill.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.Fill = _fill.Value;
        };
        _stroke.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.Stroke = _stroke.Value;
        };
        _strokeThickness = Number("描边宽度（DIP）", TypographyElement.MinStrokeThickness, TypographyElement.MaxStrokeThickness,
            static (t, v) => t.StrokeThickness = v);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("文本内容", _text),
                chips,
                Field("对齐方式", _alignment),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { _letterSpacing, _lineHeight }
                },
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = { Field("竖排", _vertical), Field("全大写", _uppercase) }
                },
                Field("自动换行", _wrapText),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = {
                        Field("填充覆盖", _fill),
                        Field("描边", _stroke)
                    }
                },
                _strokeThickness
            }
        };
    }

    void InsertToken(string token) {
        if (_target is null)
            return;
        var current = _text.Text ?? string.Empty;
        var caret = Math.Clamp(_text.CaretIndex, 0, current.Length);
        var updated = current.Insert(caret, token);
        _text.Text = updated;
        _text.CaretIndex = caret + token.Length;
        _text.Focus();
    }

    FANumberBox Number(string label, double min, double max, Action<TypographyElement, double> commit) {
        var box = new FANumberBox {
            Header = label,
            Minimum = min,
            Maximum = max,
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
        };
        AutomationProperties.SetName(box, label);
        box.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (double.IsFinite(e.NewValue) && e.NewValue >= min && e.NewValue <= max)
                commit(target, e.NewValue);
            Refresh(target);
        };
        return box;
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    public void Mount(TypographyElement target, InspectorContext context) {
        _target = target;
        _fill.Context = context;
        _fill.ResolveTarget = static host => host.View;
        _stroke.Context = context;
        _stroke.ResolveTarget = static host => host.View;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
        _fill.Context = null;
        _fill.ResolveTarget = null;
        _stroke.Context = null;
        _stroke.ResolveTarget = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((TypographyElement)sender!);

    void Refresh(TypographyElement target) {
        _refreshing = true;
        try {
            if (_text.Text != target.Text)
                _text.Text = target.Text;
            _alignment.SelectedIndex = Array.IndexOf(Alignments, target.TextAlignment);
            _vertical.IsChecked = target.Vertical;
            _uppercase.IsChecked = target.Uppercase;
            _wrapText.IsChecked = target.WrapText;
            _letterSpacing.Value = target.LetterSpacing;
            _lineHeight.Value = target.LineHeight;
            if (_fill.Value != target.Fill)
                _fill.Value = target.Fill;
            if (_stroke.Value != target.Stroke)
                _stroke.Value = target.Stroke;
            _strokeThickness.Value = target.StrokeThickness;
        } finally {
            _refreshing = false;
        }
    }
}
