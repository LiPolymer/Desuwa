using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public sealed partial class HoverOpacityModifier : Modifier {
    static readonly PropertyType<int> DurationMsType =
        Properties.Integer.WithRange(0, 60_000).WithHints(static h => h with {
            Number = (h.Number ?? new NumberHints()) with { Step = 10, LargeStep = 100, DragStep = 10, Unit = "ms", Format = "0", IsInteger = true }
        });

    internal static readonly ModelField<double> RestOpacityField = new("restOpacity", "静止不透明度",
        Properties.Ratio, 0.2, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("restOpacity", "静止不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> HoverOpacityField = new("hoverOpacity", "悬浮不透明度",
        Properties.Ratio, 0.8, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("hoverOpacity", "悬浮不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<int> DurationMsField = new("durationMs", "动画时长（毫秒）",
        DurationMsType, 200, showInInspector: false);

    public override PresentationActivity Activity => RestOpacity != HoverOpacity
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ObservableProperty] public partial double RestOpacity { get; set; } = 0.2;
    [ObservableProperty] public partial double HoverOpacity { get; set; } = 0.8;
    [ObservableProperty] public partial int DurationMs { get; set; } = 200;
}

internal static class HoverModifiers {
    internal static void Register(PluginBuilder builder) {
        builder.Modifier<HoverOpacityModifier>("hover-opacity")
            .Catalog("悬浮不透明度", "交互", static () => new FluentIcon { Icon = FluentGlyph.CursorHover, FontSize = 16 })
            .SingleInstance()
            .Runtime<HoverOpacityRuntime>()
            .Field(HoverOpacityModifier.RestOpacityField, static model => model.RestOpacity, static (model, value) => model.RestOpacity = value)
            .Field(HoverOpacityModifier.HoverOpacityField, static model => model.HoverOpacity, static (model, value) => model.HoverOpacity = value)
            .Field(HoverOpacityModifier.DurationMsField, static model => model.DurationMs, static (model, value) => model.DurationMs = value)
            .Inspector("悬浮不透明度", static ui => {
                ui.Field(HoverOpacityModifier.RestOpacityField, "静止不透明度（%）");
                ui.Field(HoverOpacityModifier.HoverOpacityField, "悬浮不透明度（%）");
                ui.Field(HoverOpacityModifier.DurationMsField, "动画时长（毫秒）");
                ui.Custom(BuildReadout);
            });
        HoverTransformModifier.Register(builder);
    }

    static Control BuildReadout(HoverOpacityModifier model, InspectorContext context) {
        var currentText = new TextBlock { Text = "—" };
        ElementHost? host = null;
        HoverOpacityRuntime? runtime = null;

        void OnLayerChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
            if (e.Property == Visual.OpacityProperty && runtime != null)
                currentText.Text = runtime.Opacity.ToString("P0");
        }

        void RefreshRuntime() {
            var next = host?.GetRuntime(model) as HoverOpacityRuntime;
            if (runtime == next) return;
            if (runtime is not null) runtime.PropertyChanged -= OnLayerChanged;
            runtime = next;
            if (runtime is not null) runtime.PropertyChanged += OnLayerChanged;
            currentText.Text = runtime?.Opacity.ToString("P0") ?? "—";
        }

        void RefreshHost() {
            var next = context.Lifetime.IsCancellationRequested ? null : context.SelectedHosts.FirstOrDefault();
            if (host == next) return;
            if (host is not null) host.RuntimesChanged -= RefreshRuntime;
            host = next;
            if (host is not null) host.RuntimesChanged += RefreshRuntime;
            RefreshRuntime();
        }

        context.PreviewChanged += RefreshHost;
        context.Lifetime.Register(() => {
            context.PreviewChanged -= RefreshHost;
            if (host is not null) host.RuntimesChanged -= RefreshRuntime;
            if (runtime is not null) runtime.PropertyChanged -= OnLayerChanged;
            host = null;
            runtime = null;
        });
        RefreshHost();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(new TextBlock {
            Text = "当前显示器 · 本层不透明度",
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(currentText, 1);
        grid.Children.Add(currentText);
        return grid;
    }
}
