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

namespace Desuwa.CorePlugin.Elements.AudioVisualizer;

public sealed class AudioVisualizerInspector : UserControl, IInspector<AudioVisualizerElement> {
    static readonly VisualizerStyle[] StyleValues = [
        VisualizerStyle.Bars,
        VisualizerStyle.MirrorWave,
        VisualizerStyle.Ring,
        VisualizerStyle.Dots
    ];

    static readonly StreamGeometry BarsIconData = BuildIcon(ctx => {
        AddRect(ctx, 2, 8, 2.5, 6);
        AddRect(ctx, 5.5, 4, 2.5, 10);
        AddRect(ctx, 9, 2, 2.5, 12);
        AddRect(ctx, 12.5, 6, 2.5, 8);
    });

    static readonly StreamGeometry WaveIconData = BuildIcon(ctx => {
        ctx.BeginFigure(new Point(1, 8), isFilled: true);
        ctx.CubicBezierTo(new Point(4, 2), new Point(6, 2), new Point(8, 8));
        ctx.CubicBezierTo(new Point(10, 14), new Point(12, 14), new Point(15, 8));
        ctx.CubicBezierTo(new Point(12, 10), new Point(10, 10), new Point(8, 8));
        ctx.CubicBezierTo(new Point(6, 6), new Point(4, 6), new Point(1, 8));
        ctx.EndFigure(isClosed: true);
    });

    static readonly StreamGeometry RingIconData = BuildIcon(ctx => {
        for (int i = 0; i < 8; i++) {
            double a = i * Math.PI / 4.0;
            double len = (i % 2 == 0) ? 3.2 : 2.0;
            double r0 = 3.8;
            double r1 = r0 + len;
            double cx = 8 + Math.Cos(a) * ((r0 + r1) * 0.5);
            double cy = 8 + Math.Sin(a) * ((r0 + r1) * 0.5);
            AddRect(ctx, cx - 0.9, cy - 0.9, 1.8, 1.8);
        }
    });

    static readonly StreamGeometry DotsIconData = BuildIcon(ctx => {
        double[] heights = [2, 4, 3, 2];
        for (int c = 0; c < 4; c++) {
            double x = 2 + c * 3.4;
            for (int r = 0; r < heights[c]; r++)
                AddRect(ctx, x, 12 - r * 3.2, 2.2, 2.2);
        }
    });

    static readonly SegmentedOption[] StyleOptions = [
        new("柱状频谱", () => StyleIcon(BarsIconData)),
        new("对称波形", () => StyleIcon(WaveIconData)),
        new("环形频谱", () => StyleIcon(RingIconData)),
        new("点阵矩阵", () => StyleIcon(DotsIconData))
    ];

    readonly SegmentedChoice _style = new(StyleOptions);
    readonly BrushEditor _fill = new() { ResolveSlot = static view => (view as AudioVisualizerView)?.FillSlot };
    readonly BrushEditor _peakFill = new() { ResolveSlot = static view => (view as AudioVisualizerView)?.PeakSlot };
    readonly StackPanel _peakFillField;

    readonly FANumberBox _barCountBox;
    readonly Slider _barCountSlider;
    readonly FANumberBox _sensitivityBox;
    readonly Slider _sensitivitySlider;
    readonly FANumberBox _smoothingBox;
    readonly Slider _smoothingSlider;
    readonly FANumberBox _barSpacingBox;
    readonly Slider _barSpacingSlider;
    readonly UniformGrid _barSpacingRow;
    readonly FANumberBox _cornerRadiusBox;
    readonly Slider _cornerRadiusSlider;
    readonly UniformGrid _cornerRadiusRow;
    readonly FANumberBox _ringInnerBox;
    readonly Slider _ringInnerSlider;
    readonly UniformGrid _ringInnerRow;

    readonly ToggleSwitch _showPeaks = new() { OnContent = "开", OffContent = "关", MinWidth = 0 };
    readonly Grid _showPeaksRow;
    readonly ToggleSwitch _mirror = new() { OnContent = "开", OffContent = "关", MinWidth = 0 };
    readonly Grid _mirrorRow;
    readonly ToggleSwitch _hideWhenSilent = new() { OnContent = "开", OffContent = "关", MinWidth = 0 };

    AudioVisualizerElement? _target;
    bool _refreshing;

    AudioVisualizerElement? Editing => _refreshing ? null : _target;

    public AudioVisualizerInspector() {
        AutomationProperties.SetName(_style, "显示样式");
        AutomationProperties.SetName(_fill, "主色画刷");
        AutomationProperties.SetName(_peakFill, "峰值颜色");
        AutomationProperties.SetName(_showPeaks, "显示峰值指示");
        AutomationProperties.SetName(_mirror, "对称镜像");
        AutomationProperties.SetName(_hideWhenSilent, "静音时自动隐藏");

        _style.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < StyleValues.Length)
                target.Style = StyleValues[index];
        };

        _fill.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.Fill = _fill.Value;
        };
        _peakFill.PropertyChanged += (_, e) => {
            if (e.Property == BrushEditor.ValueProperty && Editing is { } target)
                target.PeakFill = _peakFill.Value;
        };

        (_barCountBox, _barCountSlider, var barCountRow) = MakeNumberSlider(
            "频段数量",
            AudioVisualizerElement.MinBarCount,
            AudioVisualizerElement.MaxBarCount,
            1,
            static (t, v) => t.BarCount = (int)Math.Round(v));

        (_sensitivityBox, _sensitivitySlider, var sensitivityRow) = MakeNumberSlider(
            "灵敏度",
            AudioVisualizerElement.MinSensitivity,
            AudioVisualizerElement.MaxSensitivity,
            0.05,
            static (t, v) => t.Sensitivity = Math.Round(v, 2));

        (_smoothingBox, _smoothingSlider, var smoothingRow) = MakeNumberSlider(
            "平滑阻尼",
            AudioVisualizerElement.MinSmoothing,
            AudioVisualizerElement.MaxSmoothing,
            0.01,
            static (t, v) => t.Smoothing = Math.Round(v, 2));

        (_barSpacingBox, _barSpacingSlider, _barSpacingRow) = MakeNumberSlider(
            "条柱间距（DIP）",
            AudioVisualizerElement.MinBarSpacing,
            AudioVisualizerElement.MaxBarSpacing,
            0.5,
            static (t, v) => t.BarSpacing = Math.Round(v, 1));

        (_cornerRadiusBox, _cornerRadiusSlider, _cornerRadiusRow) = MakeNumberSlider(
            "圆角半径（DIP）",
            AudioVisualizerElement.MinCornerRadius,
            AudioVisualizerElement.MaxCornerRadius,
            0.5,
            static (t, v) => t.CornerRadius = Math.Round(v, 1));

        (_ringInnerBox, _ringInnerSlider, _ringInnerRow) = MakeNumberSlider(
            "内环比例",
            AudioVisualizerElement.MinRingInnerRadius,
            AudioVisualizerElement.MaxRingInnerRadius,
            0.01,
            static (t, v) => t.RingInnerRadius = Math.Round(v, 2));

        _showPeaks.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.ShowPeaks = _showPeaks.IsChecked == true;
        };
        _mirror.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.Mirror = _mirror.IsChecked == true;
        };
        _hideWhenSilent.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.HideWhenSilent = _hideWhenSilent.IsChecked == true;
        };

        _peakFillField = Field("峰值 / 描边画刷", _peakFill);
        _showPeaksRow = ToggleRow("显示峰值帽", _showPeaks);
        _mirrorRow = ToggleRow("对称镜像", _mirror);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("显示样式", _style),
                new UniformGrid {
                    Columns = 2,
                    ColumnSpacing = 10,
                    Children = {
                        Field("主色画刷", _fill),
                        _peakFillField
                    }
                },
                barCountRow,
                sensitivityRow,
                smoothingRow,
                _barSpacingRow,
                _cornerRadiusRow,
                _ringInnerRow,
                _showPeaksRow,
                _mirrorRow,
                ToggleRow("静音时淡出隐藏", _hideWhenSilent)
            }
        };
    }

    public void Mount(AudioVisualizerElement target, InspectorContext context) {
        _target = target;
        _fill.Context = context;
        _fill.ResolveTarget = static host => host.View;
        _peakFill.Context = context;
        _peakFill.ResolveTarget = static host => host.View;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _fill.Context = null;
        _fill.ResolveTarget = null;
        _peakFill.Context = null;
        _peakFill.ResolveTarget = null;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((AudioVisualizerElement)sender!);

    void Refresh(AudioVisualizerElement target) {
        _refreshing = true;
        try {
            _style.SelectedIndex = Array.IndexOf(StyleValues, target.Style);
            _fill.Value = target.Fill;
            _peakFill.Value = target.PeakFill;

            _barCountSlider.Value = _barCountBox.Value = target.BarCount;
            _sensitivitySlider.Value = _sensitivityBox.Value = target.Sensitivity;
            _smoothingSlider.Value = _smoothingBox.Value = target.Smoothing;
            _barSpacingSlider.Value = _barSpacingBox.Value = target.BarSpacing;
            _cornerRadiusSlider.Value = _cornerRadiusBox.Value = target.CornerRadius;
            _ringInnerSlider.Value = _ringInnerBox.Value = target.RingInnerRadius;

            _showPeaks.IsChecked = target.ShowPeaks;
            _mirror.IsChecked = target.Mirror;
            _hideWhenSilent.IsChecked = target.HideWhenSilent;

            bool isWave = target.Style == VisualizerStyle.MirrorWave;
            bool isRing = target.Style == VisualizerStyle.Ring;
            bool hasPeaks = target.Style is VisualizerStyle.Bars or VisualizerStyle.Dots;

            _barSpacingRow.IsVisible = !isWave;
            _cornerRadiusRow.IsVisible = !isWave;
            _ringInnerRow.IsVisible = isRing;
            _showPeaksRow.IsVisible = hasPeaks;
            _peakFillField.IsVisible = !isRing;
            _mirrorRow.IsVisible = !isRing;
        } finally {
            _refreshing = false;
        }
    }

    (FANumberBox Box, Slider Slider, UniformGrid Row) MakeNumberSlider(
        string label,
        double min,
        double max,
        double step,
        Action<AudioVisualizerElement, double> commit) {
        var box = new FANumberBox {
            Header = label,
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 5,
            SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact
        };
        var slider = new Slider {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 5,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetName(slider, label);

        box.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue >= min && e.NewValue <= max)
                commit(target, e.NewValue);
            else
                Refresh(target);
        };
        slider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                commit(target, e.NewValue);
        };

        var row = new UniformGrid {
            Columns = 2,
            ColumnSpacing = 10,
            Children = { box, slider }
        };
        return (box, slider, row);
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    static Grid ToggleRow(string label, ToggleSwitch toggle) {
        var text = new TextBlock {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(toggle, 1);
        return new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children = { text, toggle }
        };
    }

    static Control StyleIcon(Geometry data) => new FAPathIcon {
        Data = data,
        Width = 16,
        Height = 16,
        Stretch = Stretch.Uniform,
        IsHitTestVisible = false
    };

    static StreamGeometry BuildIcon(Action<StreamGeometryContext> draw) {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.SetFillRule(FillRule.NonZero);
        draw(ctx);
        return geometry;
    }

    static void AddRect(StreamGeometryContext ctx, double x, double y, double w, double h) {
        ctx.BeginFigure(new Point(x, y), isFilled: true);
        ctx.LineTo(new Point(x + w, y));
        ctx.LineTo(new Point(x + w, y + h));
        ctx.LineTo(new Point(x, y + h));
        ctx.EndFigure(isClosed: true);
    }
}
