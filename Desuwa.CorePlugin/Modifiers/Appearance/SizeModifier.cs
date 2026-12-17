using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class SizeModifier : Modifier {
    internal const double MinDimension = 1;
    internal const double MaxDimension = 16_384;

    [ObservableProperty] public partial double? Width { get; set; }
    [ObservableProperty] public partial double? Height { get; set; }
    [ObservableProperty] public partial double? MinWidth { get; set; }
    [ObservableProperty] public partial double? MinHeight { get; set; }
    [ObservableProperty] public partial double? MaxWidth { get; set; }
    [ObservableProperty] public partial double? MaxHeight { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<SizeModifier>("size")
            .Catalog("尺寸约束", "布局", static () => new FluentIcon { Icon = FluentGlyph.ArrowAutofitWidth, FontSize = 16 })
            .Runtime<SizeRuntime>()
            .Gizmo<SizeGizmo>(GizmoActivation.Focused)
            .Inspector<SizeInspector>("尺寸约束")
            .State(write: static (model, data) => {
                WriteOptional(data, "width", model.Width, MinDimension);
                WriteOptional(data, "height", model.Height, MinDimension);
                WriteOptional(data, "minWidth", model.MinWidth, 0);
                WriteOptional(data, "minHeight", model.MinHeight, 0);
                WriteOptional(data, "maxWidth", model.MaxWidth, MinDimension);
                WriteOptional(data, "maxHeight", model.MaxHeight, MinDimension);
            }, read: static (model, data) => {
                var width = ReadOptional(data, "width", MinDimension);
                var height = ReadOptional(data, "height", MinDimension);
                var minWidth = ReadOptional(data, "minWidth", 0);
                var minHeight = ReadOptional(data, "minHeight", 0);
                var maxWidth = ReadOptional(data, "maxWidth", MinDimension);
                var maxHeight = ReadOptional(data, "maxHeight", MinDimension);
                model.Width = width;
                model.Height = height;
                model.MinWidth = minWidth;
                model.MinHeight = minHeight;
                model.MaxWidth = maxWidth;
                model.MaxHeight = maxHeight;
            });
    }

    static void WriteOptional(JsonObject data, string key, double? value, double min) {
        if (value is { } number)
            data[key] = Validate(number, key, min);
        else
            data.Remove(key);
    }

    static double? ReadOptional(JsonObject data, string key, double min) =>
        data[key] == null ? null : Validate(CorePlugin.Required<double>(data, key), key, min);

    static double Validate(double value, string key, double min) =>
        value >= min && value <= MaxDimension
            ? value
            : throw new JsonException($"Expected '{key}' between {min} and {MaxDimension}.");
}

internal sealed class SizeRuntime : Decorator, IModifierRuntime<SizeModifier> {
    public Decorator Mount(SizeModifier model, ModifierContext context) => this;

    public void Update(SizeModifier model) {
        var minW = model.MinWidth ?? 0;
        var maxW = model.MaxWidth is { } mw ? Math.Max(minW, mw) : double.PositiveInfinity;
        var minH = model.MinHeight ?? 0;
        var maxH = model.MaxHeight is { } mh ? Math.Max(minH, mh) : double.PositiveInfinity;
        MinWidth = minW;
        MaxWidth = maxW;
        Width = model.Width ?? double.NaN;
        MinHeight = minH;
        MaxHeight = maxH;
        Height = model.Height ?? double.NaN;
    }

    internal void Preview(double? width, double? height) {
        Width = width ?? double.NaN;
        Height = height ?? double.NaN;
    }
}

internal sealed class SizeInspector : AppearanceInspector<SizeModifier> {
    readonly TextBox _width, _height, _minWidth, _minHeight, _maxWidth, _maxHeight;

    public SizeInspector() {
        _width = OptionalField("宽（DIP）", SizeModifier.MinDimension, static (m, v) => m.Width = v, static m => m.Width);
        _height = OptionalField("高（DIP）", SizeModifier.MinDimension, static (m, v) => m.Height = v, static m => m.Height);
        _minWidth = OptionalField("最小宽（DIP）", 0, static (m, v) => m.MinWidth = v, static m => m.MinWidth);
        _minHeight = OptionalField("最小高（DIP）", 0, static (m, v) => m.MinHeight = v, static m => m.MinHeight);
        _maxWidth = OptionalField("最大宽（DIP）", SizeModifier.MinDimension, static (m, v) => m.MaxWidth = v, static m => m.MaxWidth);
        _maxHeight = OptionalField("最大高（DIP）", SizeModifier.MinDimension, static (m, v) => m.MaxHeight = v, static m => m.MaxHeight);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
                    Children = {
                        Labeled("宽（DIP）", _width), Labeled("高（DIP）", _height),
                        Labeled("最小宽", _minWidth), Labeled("最小高", _minHeight),
                        Labeled("最大宽", _maxWidth), Labeled("最大高", _maxHeight)
                    }
                },
                new TextBlock { Text = "各项可留空表示自动，适用于网格和堆叠布局。", FontSize = 12, Opacity = 0.75, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
            }
        };
    }

    static StackPanel Labeled(string label, TextBox field) => new() {
        Spacing = 4, Children = { new TextBlock { Text = label }, field }
    };

    TextBox OptionalField(string label, double min, Action<SizeModifier, double?> commit, Func<SizeModifier, double?> read) {
        var box = new TextBox { PlaceholderText = "自动" };
        AutomationProperties.SetName(box, label);
        void Apply() {
            if (Editing is not { } target)
                return;
            if (string.IsNullOrWhiteSpace(box.Text)) {
                commit(target, null);
            } else if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
                       value >= min && value <= SizeModifier.MaxDimension) {
                commit(target, value);
            }
            box.Text = read(target)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            if (e.Key == Key.Enter)
                Apply();
            else if (Editing is { } target)
                box.Text = read(target)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            box.SelectAll();
        };
        return box;
    }

    protected override void ShowValues(SizeModifier target) {
        _width.Text = target.Width?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _height.Text = target.Height?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _minWidth.Text = target.MinWidth?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _minHeight.Text = target.MinHeight?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _maxWidth.Text = target.MaxWidth?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _maxHeight.Text = target.MaxHeight?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
    }
}
