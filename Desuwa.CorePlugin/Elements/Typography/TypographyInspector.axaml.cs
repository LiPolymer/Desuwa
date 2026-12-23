using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Typography;

public sealed partial class TypographyInspector : UserControl, IInspector<TypographyElement> {
    static readonly TextAlignment[] Alignments = [
        TextAlignment.Left, TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify
    ];

    static readonly SegmentedOption[] AlignmentOptions = [
        new("左对齐", static () => new FluentIcon { Icon = Icon.TextAlignLeft, FontSize = 16 }),
        new("居中", static () => new FluentIcon { Icon = Icon.TextAlignCenter, FontSize = 16 }),
        new("右对齐", static () => new FluentIcon { Icon = Icon.TextAlignRight, FontSize = 16 }),
        new("两端对齐", static () => new FluentIcon { Icon = Icon.TextAlignJustify, FontSize = 16 })
    ];

    static readonly (string Label, string Token)[] Placeholders = [
        ("问候", "{greeting}"),
        ("日期", "{date:MM.dd}"),
        ("星期", "{weekday}"),
        ("时间", "{time:HH:mm}")
    ];

    readonly SegmentedChoice _alignment = new(AlignmentOptions);
    readonly ScrubNumber _letterSpacing;
    readonly ScrubNumber _lineHeight;
    readonly BrushEditor _fill = new() { ResolveSlot = static view => (view as TypographyView)?.FillSlot };
    readonly BrushEditor _stroke = new() { ResolveSlot = static view => (view as TypographyView)?.StrokeSlot };
    readonly ScrubNumber _strokeThickness;

    TypographyElement? _target;
    bool _refreshing;

    TypographyElement? Editing => _refreshing ? null : _target;

    public TypographyInspector() {
        InitializeComponent();
        AutomationProperties.SetName(BodyBox, "文本内容");
        AutomationProperties.SetName(VerticalMode, "竖排模式");
        AutomationProperties.SetName(UppercaseMode, "全大写");
        AutomationProperties.SetName(WrapMode, "自动换行");
        AutomationProperties.SetName(_fill, "填充覆盖画刷");
        AutomationProperties.SetName(_stroke, "描边画刷");

        BodyBox.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.Text = BodyBox.Text ?? string.Empty;
        };

        foreach (var (label, token) in Placeholders) {
            var chip = new Button {
                Content = $"+ {label}",
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 12
            };
            ToolTip.SetTip(chip, $"插入 {token}");
            chip.Click += (_, _) => InsertToken(token);
            TokenChips.Children.Add(chip);
        }

        _alignment.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < Alignments.Length)
                target.TextAlignment = Alignments[index];
        };

        VerticalMode.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Vertical = VerticalMode.IsChecked == true;
        };
        UppercaseMode.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Uppercase = UppercaseMode.IsChecked == true;
        };
        WrapMode.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.WrapText = WrapMode.IsChecked == true;
        };

        _letterSpacing = Number("字距（DIP）", TypographyElement.MinLetterSpacing, TypographyElement.MaxLetterSpacing,
            static (t, v) => t.LetterSpacing = v);
        _lineHeight = Number("行距（0=自动）", 0, TypographyElement.MaxLineHeight, (t, v) => {
            if (v is > 0 and < TypographyElement.MinLineHeight && t.LineHeight == 0)
                Refresh(t);
            else
                t.LineHeight = v < TypographyElement.MinLineHeight ? 0 : v;
        });
        _lineHeight.DragStep = 1;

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
        _strokeThickness.SmallChange = 0.1;
        _strokeThickness.LargeChange = 1;

        AlignmentHost.Content = _alignment;
        SpacingHost.Child = InspectorFieldPair.Create(_letterSpacing, _lineHeight);
        FillHost.Content = _fill;
        StrokeHost.Content = _stroke;
        StrokeThicknessHost.Content = _strokeThickness;
    }

    void InsertToken(string token) {
        if (_target is null)
            return;
        var current = BodyBox.Text ?? string.Empty;
        var caret = Math.Clamp(BodyBox.CaretIndex, 0, current.Length);
        var updated = current.Insert(caret, token);
        BodyBox.Text = updated;
        BodyBox.CaretIndex = caret + token.Length;
        BodyBox.Focus();
    }

    ScrubNumber Number(string label, double min, double max, Action<TypographyElement, double> commit) {
        var box = new ScrubNumber {
            Label = label,
            Minimum = min,
            Maximum = max,
            ShowFill = false
        };
        box.ValueChanged += (_, e) => {
            if (Editing is { } target)
                commit(target, e.NewValue);
        };
        return box;
    }

    public void Mount(TypographyElement target, InspectorContext context) {
        _target = target;
        _fill.Model = target.FillModel;
        _stroke.Model = target.StrokeModel;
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
        _fill.Model = _stroke.Model = null;
        _fill.Context = null;
        _fill.ResolveTarget = null;
        _stroke.Context = null;
        _stroke.ResolveTarget = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((TypographyElement)sender!);

    void Refresh(TypographyElement target) {
        _refreshing = true;
        try {
            if (BodyBox.Text != target.Text)
                BodyBox.Text = target.Text;
            _alignment.SelectedIndex = Array.IndexOf(Alignments, target.TextAlignment);
            VerticalMode.IsChecked = target.Vertical;
            UppercaseMode.IsChecked = target.Uppercase;
            WrapMode.IsChecked = target.WrapText;
            _letterSpacing.Value = target.LetterSpacing;
            // The first step out of automatic (0) must reach a valid line height.
            _lineHeight.SmallChange = target.LineHeight == 0 ? TypographyElement.MinLineHeight : 1;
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
