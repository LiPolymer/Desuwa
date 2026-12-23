using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Shape;

public sealed partial class ShapeInspector : UserControl, IInspector<ShapeElement> {
    static readonly ShapeKind[] Kinds = [
        ShapeKind.Rectangle, ShapeKind.Ellipse, ShapeKind.Polygon,
        ShapeKind.Star, ShapeKind.Line, ShapeKind.Arc, ShapeKind.CustomPath
    ];
    static readonly string[] KindLabels = ["矩形", "椭圆", "多边形", "星形", "直线", "圆弧", "自定义路径"];

    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly string[] StretchLabels = ["原始大小", "拉伸填满", "等比适应", "等比填满"];

    readonly BrushEditor _fill = new() { AllowAcrylic = true, ResolveSlot = static view => (view as ShapeView)?.FillSlot };
    readonly BrushEditor _stroke = new() { ResolveSlot = static view => (view as ShapeView)?.StrokeSlot };
    ShapeElement? _target;
    bool _refreshing;

    ShapeElement? Editing => _refreshing ? null : _target;

    public ShapeInspector() {
        InitializeComponent();
        _kind.ItemsSource = KindLabels;
        _pathStretch.ItemsSource = StretchLabels;
        FillHost.Child = _fill;
        StrokeHost.Child = _stroke;
        AutomationProperties.SetName(_fill, "填充画刷");
        AutomationProperties.SetName(_stroke, "描边画刷");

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

        ConfigureNumber(_strokeThickness, "描边宽度（DIP）", ShapeElement.MinStrokeThickness, ShapeElement.MaxStrokeThickness,
            static (t, v) => t.StrokeThickness = v);
        _strokeThickness.SmallChange = 0.1;
        _strokeThickness.LargeChange = 1;
        _dashed.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Dashed = _dashed.IsChecked == true;
        };
        ConfigureNumber(_dashLength, "长度", ShapeElement.MinDashLength, ShapeElement.MaxDashLength,
            static (t, v) => t.DashLength = v);
        ConfigureNumber(_dashGap, "间隔", ShapeElement.MinDashGap, ShapeElement.MaxDashGap,
            static (t, v) => t.DashGap = v);

        ConfigureNumber(_cornerRadius, "圆角（DIP）", ShapeElement.MinCornerRadius, ShapeElement.MaxCornerRadius,
            static (t, v) => t.CornerRadius = v);
        ConfigureNumber(_sides, "边数 / 角数", ShapeElement.MinSides, ShapeElement.MaxSides,
            static (t, v) => t.Sides = (int)Math.Round(v), inputDigits: 0);
        ConfigureNumber(_innerRadiusRatio, "内径比例", ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio,
            static (t, v) => t.InnerRadiusRatio = v, showFill: true);
        _innerRadiusRatio.SmallChange = 0.05;
        _innerRadiusRatio.DragStep = 0.01;
        _innerRadiusRatio.LargeChange = 0.1;

        ConfigureNumber(_startAngle, "起始角°", ShapeElement.MinAngle, ShapeElement.MaxAngle,
            static (t, v) => t.StartAngle = v, showFill: true);
        ConfigureNumber(_sweepAngle, "扫掠角°", ShapeElement.MinAngle, ShapeElement.MaxAngle,
            static (t, v) => t.SweepAngle = v, showFill: true);

        ConfigureNumber(_lineAngle, "角度（°）", ShapeElement.MinLineAngle, ShapeElement.MaxLineAngle,
            static (t, v) => t.LineAngle = v, showFill: true);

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
    }

    void ConfigureNumber(ScrubNumber box, string label, double min, double max, Action<ShapeElement, double> commit,
        bool showFill = false, int? inputDigits = null) {
        box.Label = label;
        box.Minimum = min;
        box.Maximum = max;
        box.ShowFill = showFill;
        box.InputDigits = inputDigits;
        box.ValueChanged += (_, e) => {
            if (Editing is { } target)
                commit(target, e.NewValue);
        };
    }

    public void Mount(ShapeElement target, InspectorContext context) {
        _target = target;
        _pathData.Text = target.PathData;
        _pathError.IsVisible = !ShapeView.TryParsePath(target.PathData, out _);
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
            CornerRadiusRow.IsVisible = target.Kind == ShapeKind.Rectangle;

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
