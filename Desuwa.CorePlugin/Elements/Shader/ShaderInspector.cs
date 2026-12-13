using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Shader;

public sealed class ShaderInspector : UserControl, IInspector<ShaderElement> {
    static readonly ShaderPreset[] Presets = [
        ShaderPreset.Aurora, ShaderPreset.MeshGradient, ShaderPreset.Starfield,
        ShaderPreset.Waves, ShaderPreset.Plasma, ShaderPreset.Custom
    ];
    static readonly string[] PresetLabels = ["极光", "流体渐变", "视差星河", "丝带波浪", "霓虹光晕", "自定义 SKSL"];

    readonly ComboBox _preset = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = PresetLabels };
    readonly ColorPicker _primary = CreatePicker("主色");
    readonly ColorPicker _secondary = CreatePicker("辅色");
    readonly ColorPicker _accent = CreatePicker("点缀色");
    readonly FANumberBox _speed = new() {
        Header = "动画速度", Minimum = 0, Maximum = ShaderElement.MaxSpeed, SmallChange = 0.2,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact, SimpleNumberFormat = "0.##"
    };
    readonly FANumberBox _scale = new() {
        Header = "图案缩放", Minimum = ShaderElement.MinScale, Maximum = ShaderElement.MaxScale, SmallChange = 0.2,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact, SimpleNumberFormat = "0.##"
    };
    readonly StackPanel _customSection = new() { Spacing = 8, IsVisible = false };
    readonly TextBox _code = new() {
        AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Consolas"),
        FontSize = 12, MinHeight = 160, MaxHeight = 280
    };
    readonly TextBlock _error = new() {
        IsVisible = false, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.OrangeRed
    };
    readonly Button _loadTemplate = new() { Content = "载入极光模板", HorizontalAlignment = HorizontalAlignment.Left };

    ShaderElement? _target;
    bool _refreshing;
    ShaderElement? Editing => _refreshing ? null : _target;

    public ShaderInspector() {
        AutomationProperties.SetName(_preset, "着色器预设");
        AutomationProperties.SetName(_speed, "动画速度");
        AutomationProperties.SetName(_scale, "图案缩放");
        AutomationProperties.SetName(_code, "SKSL 代码");

        _preset.SelectionChanged += (_, _) => {
            if (Editing is { } target && _preset.SelectedIndex >= 0)
                target.Preset = Presets[_preset.SelectedIndex];
        };
        _primary.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.PrimaryColor = e.NewColor;
        };
        _secondary.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.SecondaryColor = e.NewColor;
        };
        _accent.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.AccentColor = e.NewColor;
        };
        _speed.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= 0 and <= ShaderElement.MaxSpeed)
                target.Speed = e.NewValue;
            else
                Refresh(target);
        };
        _scale.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= ShaderElement.MinScale and <= ShaderElement.MaxScale)
                target.Scale = e.NewValue;
            else
                Refresh(target);
        };
        _code.TextChanged += (_, _) => {
            if (Editing is { } target)
                target.CustomCode = _code.Text ?? string.Empty;
        };
        _loadTemplate.Click += (_, _) => {
            if (_target is { } target)
                target.CustomCode = ShaderPresets.Aurora;
        };

        var headerRow = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = {
                new TextBlock { Text = "SKSL 片段着色器", VerticalAlignment = VerticalAlignment.Center },
                _loadTemplate
            }
        };
        Avalonia.Controls.Grid.SetColumn(_loadTemplate, 1);
        _customSection.Children.Add(headerRow);
        _customSection.Children.Add(_code);
        _customSection.Children.Add(_error);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("效果预设", _preset),
                new UniformGrid {
                    Columns = 3, ColumnSpacing = 8,
                    Children = { Field("主色", _primary), Field("辅色", _secondary), Field("点缀色", _accent) }
                },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _speed, _scale } },
                _customSection
            }
        };
    }

    static ColorPicker CreatePicker(string name) {
        var picker = new ColorPicker {
            IsAlphaEnabled = false, IsAlphaVisible = false, IsHexInputVisible = true,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(picker, name);
        return picker;
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, control }
    };

    public void Mount(ShaderElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        target.CompileErrorChanged += OnCompileErrorChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null) {
            _target.PropertyChanged -= OnChanged;
            _target.CompileErrorChanged -= OnCompileErrorChanged;
        }
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((ShaderElement)sender!);
    void OnCompileErrorChanged() {
        if (_target is not null)
            ShowError(_target.CompileError);
    }

    void Refresh(ShaderElement target) {
        _refreshing = true;
        try {
            _preset.SelectedIndex = Array.IndexOf(Presets, target.Preset);
            _primary.Color = target.PrimaryColor;
            _secondary.Color = target.SecondaryColor;
            _accent.Color = target.AccentColor;
            _speed.Value = target.Speed;
            _scale.Value = target.Scale;
            _customSection.IsVisible = target.Preset == ShaderPreset.Custom;
            if (_code.Text != target.CustomCode)
                _code.Text = target.CustomCode;
            ShowError(target.CompileError);
        } finally {
            _refreshing = false;
        }
    }

    void ShowError(string? error) {
        _error.Text = error;
        _error.IsVisible = !string.IsNullOrWhiteSpace(error);
    }
}
