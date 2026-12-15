using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Shape;

public sealed class ShapeInspector : UserControl, IInspector<ShapeElement> {
    static readonly ShapeKind[] Kinds = [
        ShapeKind.Rectangle, ShapeKind.Ellipse, ShapeKind.Polygon,
        ShapeKind.Star, ShapeKind.Line, ShapeKind.Arc, ShapeKind.CustomPath
    ];
    static readonly string[] KindLabels = ["矩形", "椭圆", "多边形", "星形", "直线", "圆弧", "自定义路径"];

    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];

    readonly ComboBox _kind = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = KindLabels };
    readonly BrushEditor _fill = new() { AllowAcrylic = true, ResolveSlot = static view => (view as ShapeView)?.FillSlot };
    readonly BrushEditor _stroke = new() { ResolveSlot = static view => (view as ShapeView)?.StrokeSlot };
    readonly FANumberBox _strokeThickness;
    readonly ToggleSwitch _dashed = new() { OnContent = "开启", OffContent = "关闭" };
    readonly FANumberBox _dashLength;
    readonly FANumberBox _dashGap;
    readonly Control _dashRow;

    readonly FANumberBox _cornerRadius;
    readonly FANumberBox _sides;
    readonly FANumberBox _innerRadiusRatio;
    readonly FANumberBox _startAngle;
    readonly FANumberBox _sweepAngle;
    readonly Control _arcRow;
    readonly FANumberBox _lineAngle;
    readonly TextBox _pathData = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 64,
        MaxHeight = 140,
        PlaceholderText = "输入 SVG 路径数据 (如 M 0,0 L 100,100)…"
    };
    readonly ComboBox _pathStretch = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = StretchLabels };
    readonly Control _pathSection;
    readonly TextBlock _pathError = new() {
        IsVisible = false, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        Text = "路径尚不可绘制，未保存。按 Esc 恢复上次有效路径。"
    };
    readonly TextBlock _hint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = .75 };

    ShapeElement? _target;
    bool _refreshing;

    ShapeElement? Editing => _refreshing ? null : _target;

    public ShapeInspector() {
        AutomationProperties.SetName(_kind, "图形类型");
        AutomationProperties.SetName(_fill, "填充画刷");
        AutomationProperties.SetName(_stroke, "描边画刷");
        AutomationProperties.SetName(_dashed, "虚线描边");
        AutomationProperties.SetName(_pathData, "路径数据");
        AutomationProperties.SetName(_pathStretch, "路径缩放");

        _kind.SelectionChanged += (_, _) => {
            if (Editing is { } target && _kind.SelectedIndex >= 0)
                target.Kind = Kinds[_kind.SelectedIndex];
        };

        _fill.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.Fill = _fill.Value;
        };
        _stroke.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.Stroke = _stroke.Value;
        };

        _strokeThickness = Number("描边宽度（DIP）", ShapeElement.MinStrokeThickness, ShapeElement.MaxStrokeThickness,
            static (t, v) => t.StrokeThickness = v);
        _dashed.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Dashed = _dashed.IsChecked == true;
        };
        _dashLength = Number("虚线长度", ShapeElement.MinDashLength, ShapeElement.MaxDashLength,
            static (t, v) => t.DashLength = v);
        _dashGap = Number("虚线间隔", ShapeElement.MinDashGap, ShapeElement.MaxDashGap,
            static (t, v) => t.DashGap = v);
        _dashRow = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = { _dashLength, _dashGap }
        };

        _cornerRadius = Number("圆角（DIP）", ShapeElement.MinCornerRadius, ShapeElement.MaxCornerRadius,
            static (t, v) => t.CornerRadius = v);
        _sides = Number("边数 / 角数", ShapeElement.MinSides, ShapeElement.MaxSides,
            static (t, v) => t.Sides = (int)Math.Round(v));
        _innerRadiusRatio = Number("内径比例", ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio,
            static (t, v) => t.InnerRadiusRatio = v);
        _innerRadiusRatio.SmallChange = 0.05;

        _startAngle = Number("起始角（°）", ShapeElement.MinAngle, ShapeElement.MaxAngle,
            static (t, v) => t.StartAngle = v);
        _sweepAngle = Number("扫掠角（°）", ShapeElement.MinAngle, ShapeElement.MaxAngle,
            static (t, v) => t.SweepAngle = v);
        _arcRow = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = { _startAngle, _sweepAngle }
        };

        _lineAngle = Number("角度（°）", ShapeElement.MinLineAngle, ShapeElement.MaxLineAngle,
            static (t, v) => t.LineAngle = v);

        _pathData.TextChanging += (_, _) => {
            if (Editing is not { } target)
                return;
            var text = _pathData.Text ?? string.Empty;
            _pathError.IsVisible = !ShapeView.TryParsePath(text, out _);
            if (!_pathError.IsVisible)
                target.PathData = text;
        };
        _pathData.KeyDown += (_, e) => {
            if (e.Key != Key.Escape || !_pathError.IsVisible || Editing is not { } target)
                return;
            _pathData.Text = target.PathData;
            _pathData.SelectAll();
            e.Handled = true;
        };
        _pathStretch.SelectionChanged += (_, _) => {
            if (Editing is { } target && _pathStretch.SelectedIndex >= 0)
                target.PathStretch = Stretches[_pathStretch.SelectedIndex];
        };
        _pathSection = new StackPanel {
            Spacing = 8,
            Children = {
                Field("SVG 路径数据", _pathData), _pathError,
                Field("路径缩放方式", _pathStretch)
            }
        };

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("图形类型", _kind),
                _hint,
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = {
                        Field("填充", _fill),
                        Field("描边", _stroke)
                    }
                },
                _strokeThickness,
                Field("虚线描边", _dashed),
                _dashRow,
                _cornerRadius,
                _sides,
                _innerRadiusRatio,
                _arcRow,
                _lineAngle,
                _pathSection
            }
        };
    }

    FANumberBox Number(string label, double min, double max, Action<ShapeElement, double> commit) {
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
            else
                Refresh(target);
        };
        return box;
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    public void Mount(ShapeElement target, InspectorContext context) {
        _target = target;
        _pathData.Text = target.PathData;
        _pathError.IsVisible = !ShapeView.TryParsePath(target.PathData, out _);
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

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((ShapeElement)sender!);

    void Refresh(ShapeElement target) {
        _refreshing = true;
        try {
            _kind.SelectedIndex = Array.IndexOf(Kinds, target.Kind);
            _hint.Text = target.Kind switch {
                ShapeKind.Rectangle => "水平拖动画布内的圆点可调圆角。",
                ShapeKind.Star => "拖动星形内侧圆点可调内径。",
                ShapeKind.Line => "拖动圆点旋转直线，按 Shift 每 15° 吸附。",
                ShapeKind.Arc => "圆点旋转圆弧，方点调整扫掠角。按 Shift 每 15° 吸附。",
                _ => null
            };
            _hint.IsVisible = _hint.Text != null;
            if (_fill.Value != target.Fill)
                _fill.Value = target.Fill;
            if (_stroke.Value != target.Stroke)
                _stroke.Value = target.Stroke;
            _strokeThickness.Value = target.StrokeThickness;
            _dashed.IsChecked = target.Dashed;
            _dashLength.Value = target.DashLength;
            _dashGap.Value = target.DashGap;
            _dashRow.IsVisible = target.Dashed;

            _cornerRadius.Value = target.CornerRadius;
            _cornerRadius.IsVisible = target.Kind == ShapeKind.Rectangle;

            _sides.Value = target.Sides;
            _sides.IsVisible = target.Kind is ShapeKind.Polygon or ShapeKind.Star;

            _innerRadiusRatio.Value = target.InnerRadiusRatio;
            _innerRadiusRatio.IsVisible = target.Kind == ShapeKind.Star;

            _startAngle.Value = target.StartAngle;
            _sweepAngle.Value = target.SweepAngle;
            _arcRow.IsVisible = target.Kind == ShapeKind.Arc;

            _lineAngle.Value = target.LineAngle;
            _lineAngle.IsVisible = target.Kind == ShapeKind.Line;

            if (!_pathError.IsVisible && _pathData.Text != target.PathData)
                _pathData.Text = target.PathData;
            _pathStretch.SelectedIndex = Array.IndexOf(Stretches, target.PathStretch);
            _pathSection.IsVisible = target.Kind == ShapeKind.CustomPath;
        } finally {
            _refreshing = false;
        }
    }
}
