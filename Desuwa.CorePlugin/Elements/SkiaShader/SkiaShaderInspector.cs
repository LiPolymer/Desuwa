using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.SkiaShader;

public sealed class SkiaShaderInspector : UserControl, IInspector<SkiaShaderElement> {
    static readonly (ShaderPreset Preset, string Label)[] Presets = [
        (ShaderPreset.MeshGradient, "流体网格渐变"),
        (ShaderPreset.Aurora, "极光夜幕"),
        (ShaderPreset.Nebula, "星云迷雾"),
        (ShaderPreset.Ripples, "水波涟漪"),
        (ShaderPreset.CyberGrid, "赛博网格"),
        (ShaderPreset.Halftone, "半调点阵"),
        (ShaderPreset.Custom, "自定义 SkSL"),
    ];

    const string UniformCheatSheet =
        "uniform float2 iResolution;   // 画布尺寸 (px)\n" +
        "uniform float  iTime;         // 累计相位 (s)\n" +
        "uniform float2 iMouse;        // 归一化指针 (0..1)\n" +
        "uniform float  iScale;        // 缩放 (0.2..5.0)\n" +
        "uniform float  iIntensity;    // 强度 (0.0..1.0)\n" +
        "uniform float  iComplexity;   // 复杂度 (0.0..1.0)\n" +
        "uniform half4  iColor1..4;    // 配色 1..4\n" +
        "half4 main(float2 fragCoord)";

    readonly ComboBox _preset = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = Presets.Select(static p => p.Label).ToArray()
    };
    readonly ColorPicker _color1 = CreateColorPicker("颜色 1");
    readonly ColorPicker _color2 = CreateColorPicker("颜色 2");
    readonly ColorPicker _color3 = CreateColorPicker("颜色 3");
    readonly ColorPicker _color4 = CreateColorPicker("颜色 4");
    readonly Button _resetColors = new() {
        Content = "重置为预设配色",
        HorizontalAlignment = HorizontalAlignment.Right
    };

    readonly Slider _speedSlider, _scaleSlider, _intensitySlider, _complexitySlider;
    readonly FANumberBox _speedNumber, _scaleNumber, _intensityNumber, _complexityNumber;

    readonly ToggleSwitch _playing = new() {
        OnContent = "播放",
        OffContent = "暂停"
    };
    readonly ToggleSwitch _pointerReactive = new() {
        OnContent = "开启",
        OffContent = "关闭"
    };

    readonly StackPanel _customSection = new() { Spacing = 8, IsVisible = false };
    readonly TextBox _customCode = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New, monospace"),
        FontSize = 11.5,
        MinHeight = 150,
        MaxHeight = 300,
        PlaceholderText = "输入 SkSL 代码…"
    };
    readonly FAInfoBar _compileErrorBar = new() {
        Title = "SkSL 编译错误",
        Severity = FAInfoBarSeverity.Error,
        IsClosable = false,
        IsOpen = false,
        IsVisible = false
    };

    SkiaShaderElement? _target;
    bool _refreshing;

    SkiaShaderElement? Editing => _refreshing ? null : _target;

    public SkiaShaderInspector() {
        AutomationProperties.SetName(_preset, "预设效果");
        _preset.SelectionChanged += (_, _) => {
            if (Editing is not { } target || _preset.SelectedIndex < 0 || _preset.SelectedIndex >= Presets.Length)
                return;
            var selected = Presets[_preset.SelectedIndex].Preset;
            if (selected == target.Preset)
                return;
            if (selected == ShaderPreset.Custom) {
                target.Preset = ShaderPreset.Custom;
                if (string.IsNullOrWhiteSpace(target.CustomSksl))
                    target.CustomSksl = ShaderPresets.CustomStarterTemplate;
            } else {
                target.ApplyPresetDefaults(selected);
            }
        };

        _color1.ColorChanged += (_, e) => {
            if (Editing is { } target) target.Color1 = e.NewColor;
        };
        _color2.ColorChanged += (_, e) => {
            if (Editing is { } target) target.Color2 = e.NewColor;
        };
        _color3.ColorChanged += (_, e) => {
            if (Editing is { } target) target.Color3 = e.NewColor;
        };
        _color4.ColorChanged += (_, e) => {
            if (Editing is { } target) target.Color4 = e.NewColor;
        };

        AutomationProperties.SetName(_resetColors, "重置为预设配色");
        _resetColors.Click += (_, _) => {
            if (Editing is { } target && target.Preset != ShaderPreset.Custom)
                target.ApplyPresetColors(target.Preset);
        };

        (_speedNumber, _speedSlider) = MakeSliderControl(
            "速度", SkiaShaderElement.MinSpeed, SkiaShaderElement.MaxSpeed, 0.05, 0.1, "0.##",
            static (m, v) => m.Speed = v);
        (_scaleNumber, _scaleSlider) = MakeSliderControl(
            "缩放", SkiaShaderElement.MinScale, SkiaShaderElement.MaxScale, 0.05, 0.1, "0.##",
            static (m, v) => m.Scale = v);
        (_intensityNumber, _intensitySlider) = MakeSliderControl(
            "强度（%）", 0, 100, 1, 5, "0",
            static (m, v) => m.Intensity = v / 100.0);
        (_complexityNumber, _complexitySlider) = MakeSliderControl(
            "复杂度（%）", 0, 100, 1, 5, "0",
            static (m, v) => m.Complexity = v / 100.0);

        AutomationProperties.SetName(_playing, "播放动画");
        _playing.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.IsPlaying = _playing.IsChecked == true;
        };

        AutomationProperties.SetName(_pointerReactive, "鼠标交互");
        _pointerReactive.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.PointerReactive = _pointerReactive.IsChecked == true;
        };

        AutomationProperties.SetName(_customCode, "SkSL 着色器代码");
        ScrollViewer.SetHorizontalScrollBarVisibility(_customCode, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_customCode, ScrollBarVisibility.Auto);
        _customCode.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.CustomSksl = _customCode.Text ?? string.Empty;
        };

        var restoreTemplate = new Button {
            Content = "恢复模板",
            Padding = new Thickness(8, 3),
            FontSize = 12
        };
        AutomationProperties.SetName(restoreTemplate, "恢复模板");
        restoreTemplate.Click += (_, _) => {
            if (Editing is { } target)
                target.CustomSksl = ShaderPresets.CustomStarterTemplate;
        };

        var codeHeader = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = {
                new TextBlock { Text = "SkSL 着色器代码", VerticalAlignment = VerticalAlignment.Center },
                restoreTemplate
            }
        };
        Avalonia.Controls.Grid.SetColumn(restoreTemplate, 1);

        var cheatSheetCard = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
            Child = new StackPanel {
                Spacing = 4,
                Children = {
                    new TextBlock { Text = "可用 Uniform 参考", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Opacity = 0.85 },
                    new TextBlock {
                        Text = UniformCheatSheet,
                        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New, monospace"),
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.8
                    }
                }
            }
        };

        _customSection.Children.Add(codeHeader);
        _customSection.Children.Add(_customCode);
        _customSection.Children.Add(_compileErrorBar);
        _customSection.Children.Add(cheatSheetCard);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("预设效果", _preset),
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
                    Children = {
                        Field("颜色 1", _color1),
                        Field("颜色 2", _color2),
                        Field("颜色 3", _color3),
                        Field("颜色 4", _color4)
                    }
                },
                _resetColors,
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _speedNumber, _speedSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _scaleNumber, _scaleSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _intensityNumber, _intensitySlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _complexityNumber, _complexitySlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { Field("播放动画", _playing), Field("鼠标交互", _pointerReactive) } },
                _customSection
            }
        };
    }

    static ColorPicker CreateColorPicker(string label) {
        var picker = new ColorPicker {
            IsAlphaEnabled = true,
            IsAlphaVisible = true,
            IsHexInputVisible = true,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(picker, label);
        return picker;
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    (FANumberBox Box, Slider Slider) MakeSliderControl(
        string label,
        double min,
        double max,
        double sliderStep,
        double smallChange,
        string numberFormat,
        Action<SkiaShaderElement, double> commit) {
        var slider = new Slider {
            Minimum = min,
            Maximum = max,
            TickFrequency = sliderStep,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                commit(target, Math.Round(e.NewValue, 2));
        };

        var box = new FANumberBox {
            Header = label,
            Minimum = min,
            Maximum = max,
            SmallChange = smallChange,
            SimpleNumberFormat = numberFormat,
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

        return (box, slider);
    }

    public void Mount(SkiaShaderElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnTargetChanged;
        target.CompileErrorChanged += OnCompileErrorChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null) {
            _target.PropertyChanged -= OnTargetChanged;
            _target.CompileErrorChanged -= OnCompileErrorChanged;
        }
        _target = null;
    }

    void OnTargetChanged(object? sender, PropertyChangedEventArgs e) => Refresh((SkiaShaderElement)sender!);

    void OnCompileErrorChanged() {
        if (_target is not null)
            RefreshCompileError(_target);
    }

    void Refresh(SkiaShaderElement target) {
        _refreshing = true;
        try {
            _preset.SelectedIndex = Array.FindIndex(Presets, p => p.Preset == target.Preset);
            _color1.Color = target.Color1;
            _color2.Color = target.Color2;
            _color3.Color = target.Color3;
            _color4.Color = target.Color4;
            _resetColors.IsVisible = target.Preset != ShaderPreset.Custom;

            _speedSlider.Value = _speedNumber.Value = target.Speed;
            _scaleSlider.Value = _scaleNumber.Value = target.Scale;
            _intensitySlider.Value = _intensityNumber.Value = Math.Round(target.Intensity * 100.0);
            _complexitySlider.Value = _complexityNumber.Value = Math.Round(target.Complexity * 100.0);

            _playing.IsChecked = target.IsPlaying;
            _pointerReactive.IsChecked = target.PointerReactive;

            bool isCustom = target.Preset == ShaderPreset.Custom;
            _customSection.IsVisible = isCustom;
            if (_customCode.Text != target.CustomSksl)
                _customCode.Text = target.CustomSksl;

            RefreshCompileError(target);
        } finally {
            _refreshing = false;
        }
    }

    void RefreshCompileError(SkiaShaderElement target) {
        bool hasError = target.Preset == ShaderPreset.Custom && !string.IsNullOrEmpty(target.CompileError);
        _compileErrorBar.Message = target.CompileError ?? string.Empty;
        _compileErrorBar.IsOpen = hasError;
        _compileErrorBar.IsVisible = hasError;
    }
}
