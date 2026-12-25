using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Shape;

internal static class ShapeInspectorHelpers {
    internal static Control CreateGizmoHint(ShapeElement target, InspectorContext context) {
        var hint = new TextBlock {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("TextFillColorSecondaryBrush"));

        void Refresh() {
            hint.Text = target.Kind switch {
                ShapeKind.Rectangle => "水平拖动画布内的圆点可调圆角。",
                ShapeKind.Star => "拖动星形内侧圆点可调内径。",
                ShapeKind.Line => "拖动圆点旋转直线，按 Shift 每 15° 吸附。",
                ShapeKind.Arc => "圆点旋转圆弧，方点调整扫掠角。按 Shift 每 15° 吸附。",
                _ => null
            };
            hint.IsVisible = hint.Text != null;
        }

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ShapeElement.Kind))
                Refresh();
        }

        target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => target.PropertyChanged -= OnChanged);
        Refresh();
        return hint;
    }

    internal static Control CreatePathDataEditor(ShapeElement target, InspectorContext context) {
        var label = new TextBlock { Text = "SVG 路径数据", FontSize = 12 };
        var box = new TextBox {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 140,
            PlaceholderText = "例如 M 0,0 L 100,100",
            Text = target.PathData
        };
        AutomationProperties.SetName(box, "路径数据");
        var error = new TextBlock {
            IsVisible = !ShapeView.TryParsePath(target.PathData, out _),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = "路径尚不可绘制，未保存。按 Esc 恢复上次有效路径。"
        };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("SystemFillColorCriticalBrush"));
        var panel = new StackPanel {
            Spacing = 6,
            IsVisible = target.Kind == ShapeKind.CustomPath,
            Children = { label, box, error }
        };
        FieldHost.Identify(panel, target, ShapeElement.PathDataField.Id);

        bool refreshing = false;
        box.TextChanging += (_, _) => {
            if (refreshing) return;
            var text = box.Text ?? string.Empty;
            error.IsVisible = !ShapeView.TryParsePath(text, out _);
            if (!error.IsVisible)
                target.PathData = text;
        };
        box.KeyDown += (_, e) => {
            if (e.Key != Key.Escape || !error.IsVisible)
                return;
            box.Text = target.PathData;
            box.SelectAll();
            e.Handled = true;
        };

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ShapeElement.Kind)) {
                panel.IsVisible = target.Kind == ShapeKind.CustomPath;
            } else if (e.PropertyName == nameof(ShapeElement.PathData) && !error.IsVisible && box.Text != target.PathData) {
                refreshing = true;
                try {
                    box.Text = target.PathData;
                } finally {
                    refreshing = false;
                }
            }
        }

        target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => target.PropertyChanged -= OnChanged);
        return panel;
    }
}
