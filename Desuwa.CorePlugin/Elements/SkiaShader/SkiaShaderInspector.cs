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

internal static class SkiaShaderInspectorHelpers {
    static readonly (ShaderPreset Preset, string Label)[] Presets = [
        (ShaderPreset.MeshGradient, "流体网格渐变"),
        (ShaderPreset.Aurora, "极光夜幕"),
        (ShaderPreset.Nebula, "星云迷雾"),
        (ShaderPreset.Ripples, "水波涟漪"),
        (ShaderPreset.CyberGrid, "赛博网格"),
        (ShaderPreset.Halftone, "半调点阵"),
        (ShaderPreset.Custom, "自定义 SkSL")
    ];

    internal const string UniformCheatSheet =
        "uniform float2 iResolution;   // 画布尺寸 (px)\n" +
        "uniform float  iTime;         // 累计相位 (s)\n" +
        "uniform float2 iMouse;        // 归一化指针 (0..1)\n" +
        "uniform float  iScale;        // 缩放 (0.2..5.0)\n" +
        "uniform float  iIntensity;    // 强度 (0.0..1.0)\n" +
        "uniform float  iComplexity;   // 复杂度 (0.0..1.0)\n" +
        "uniform half4 iColor1; uniform half4 iColor2;\n" +
        "uniform half4 iColor3; uniform half4 iColor4;\n" +
        "half4 main(float2 fragCoord)";

    internal static Control CreatePresetSelector(IReadOnlyList<SkiaShaderElement> targets, InspectorContext context) {
        bool isMixed = targets.Count > 1 && targets.Any(t => t.Preset != targets[0].Preset);
        var combo = new ComboBox {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "— 混合值 —",
            ItemsSource = Presets.Select(static p => p.Label).ToArray(),
            SelectedIndex = isMixed ? -1 : Array.FindIndex(Presets, p => p.Preset == targets[0].Preset)
        };
        AutomationProperties.SetName(combo, "预设效果");

        var resetColors = new Button {
            Content = "重置为预设配色",
            HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = !isMixed && targets[0].Preset != ShaderPreset.Custom
        };
        AutomationProperties.SetName(resetColors, "重置为预设配色");

        bool refreshing = false;
        combo.SelectionChanged += (_, _) => {
            if (refreshing || combo.SelectedIndex < 0 || combo.SelectedIndex >= Presets.Length)
                return;
            var selected = Presets[combo.SelectedIndex].Preset;
            foreach (var target in targets) {
                if (selected == ShaderPreset.Custom) {
                    target.Preset = ShaderPreset.Custom;
                    if (string.IsNullOrWhiteSpace(target.CustomSksl))
                        target.CustomSksl = ShaderPresets.CustomStarterTemplate;
                } else {
                    target.ApplyPresetDefaults(selected);
                }
            }
        };
        resetColors.Click += (_, _) => {
            foreach (var target in targets) {
                if (target.Preset != ShaderPreset.Custom)
                    target.ApplyPresetColors(target.Preset);
            }
        };

        void Sync() {
            refreshing = true;
            try {
                bool mixed = targets.Count > 1 && targets.Any(t => t.Preset != targets[0].Preset);
                combo.SelectedIndex = mixed ? -1 : Array.FindIndex(Presets, p => p.Preset == targets[0].Preset);
                resetColors.IsVisible = !mixed && targets[0].Preset != ShaderPreset.Custom;
            } finally {
                refreshing = false;
            }
        }

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(SkiaShaderElement.Preset))
                Sync();
        }

        foreach (var target in targets)
            target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => {
            foreach (var target in targets)
                target.PropertyChanged -= OnChanged;
        });

        var root = new StackPanel {
            Spacing = 6,
            Children = {
                new TextBlock { Text = "预设效果", FontSize = 12 },
                combo,
                resetColors
            }
        };
        if (targets.Count == 1)
            FieldHost.Identify(root, targets[0], SkiaShaderElement.PresetField.Id);
        return root;
    }

    internal static Control CreateCustomSkslEditor(SkiaShaderElement target, InspectorContext context) {
        var codeBox = new TextBox {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New, monospace"),
            FontSize = 11.5,
            MinHeight = 150,
            MaxHeight = 300,
            PlaceholderText = "输入 SkSL 代码…",
            Text = target.CustomSksl
        };
        AutomationProperties.SetName(codeBox, "SkSL 着色器代码");
        ScrollViewer.SetHorizontalScrollBarVisibility(codeBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(codeBox, ScrollBarVisibility.Auto);

        var compileErrorBar = new FAInfoBar {
            Title = "SkSL 编译错误",
            Severity = FAInfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
            IsVisible = false
        };

        var restoreTemplate = new Button {
            Content = "恢复模板",
            Padding = new Thickness(8, 3),
            FontSize = 12
        };
        AutomationProperties.SetName(restoreTemplate, "恢复模板");
        restoreTemplate.Click += (_, _) => target.CustomSksl = ShaderPresets.CustomStarterTemplate;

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
        cheatSheetCard.Bind(Border.BorderBrushProperty, cheatSheetCard.GetResourceObservable("CardStrokeColorDefaultBrush"));
        cheatSheetCard.Bind(Border.BackgroundProperty, cheatSheetCard.GetResourceObservable("CardBackgroundFillColorSecondaryBrush"));

        var section = new StackPanel {
            Spacing = 8,
            IsVisible = target.Preset == ShaderPreset.Custom,
            Children = { codeHeader, codeBox, compileErrorBar, cheatSheetCard }
        };
        FieldHost.Identify(section, target, SkiaShaderElement.CustomSkslField.Id);

        bool refreshing = false;
        codeBox.TextChanged += (_, _) => {
            if (!refreshing)
                target.CustomSksl = codeBox.Text ?? string.Empty;
        };

        void RefreshCompileError() {
            bool hasError = target.Preset == ShaderPreset.Custom && !string.IsNullOrEmpty(target.CompileError);
            compileErrorBar.Message = target.CompileError ?? string.Empty;
            compileErrorBar.IsOpen = hasError;
            compileErrorBar.IsVisible = hasError;
        }

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(SkiaShaderElement.Preset)) {
                section.IsVisible = target.Preset == ShaderPreset.Custom;
                RefreshCompileError();
            } else if (e.PropertyName == nameof(SkiaShaderElement.CustomSksl) && codeBox.Text != target.CustomSksl) {
                refreshing = true;
                try {
                    codeBox.Text = target.CustomSksl;
                } finally {
                    refreshing = false;
                }
            }
        }

        target.PropertyChanged += OnChanged;
        target.CompileErrorChanged += RefreshCompileError;
        context.Lifetime.Register(() => {
            target.PropertyChanged -= OnChanged;
            target.CompileErrorChanged -= RefreshCompileError;
        });

        RefreshCompileError();
        return section;
    }
}
