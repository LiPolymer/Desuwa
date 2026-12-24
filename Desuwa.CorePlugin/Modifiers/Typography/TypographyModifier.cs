using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Typography;

public sealed partial class TypographyModifier : Modifier {
    internal const double MinFontSize = 6;
    internal const double MaxFontSize = 512;
    internal static readonly ModelField<string> FontFamilyField =
        new ModelField<string>("fontFamily", "字体", "", Transient: true, ShowInInspector: false)
            .WithEditor(TypographyInspector.EditFont);

    [ObservableProperty] public partial string? FontFamily { get; set; }
    [ObservableProperty] public partial double? FontSize { get; set; }
    [ObservableProperty] public partial FontWeight? FontWeight { get; set; }
    [ObservableProperty] public partial bool? Italic { get; set; }
    public BrushModel ForegroundModel { get; }
    public BrushSpec? Foreground { get => ForegroundModel.Value; set => ForegroundModel.Value = value; }

    public TypographyModifier() => ForegroundModel = new(this, () => OnPropertyChanged(nameof(Foreground)));

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<TypographyModifier>("typography")
            .Catalog("字体与排版", "文本", static () => new FluentIcon { Icon = FluentGlyph.TextFont, FontSize = 16 })
            .Requires<ITextElement>("仅适用于支持文本样式的组件。")
            .Runtime<TypographyRuntime>()
            .Owned("foreground", static model => model.ForegroundModel)
            .Field(FontFamilyField,
                static m => m.FontFamily ?? "", static (m, value) => m.FontFamily = string.IsNullOrWhiteSpace(value) ? null : value)
            .Inspector<TypographyInspector>("字体与排版")
            .State(write: static (model, data) => {
                if (!string.IsNullOrWhiteSpace(model.FontFamily))
                    data["fontFamily"] = model.FontFamily.Trim();
                else
                    data.Remove("fontFamily");

                if (model.FontSize is { } size)
                    data["fontSize"] = ValidateSize(size);
                else
                    data.Remove("fontSize");

                if (model.FontWeight is { } weight)
                    data["fontWeight"] = WriteWeight(weight);
                else
                    data.Remove("fontWeight");

                if (model.Italic is { } italic)
                    data["italic"] = italic;
                else
                    data.Remove("italic");
            }, read: static (model, data) => {
                var family = data["fontFamily"] == null ? null : CorePlugin.Required<string>(data, "fontFamily").Trim();
                if (string.IsNullOrWhiteSpace(family))
                    family = null;
                var size = data["fontSize"] == null ? null : (double?)ValidateSize(CorePlugin.Required<double>(data, "fontSize"));
                var weight = data["fontWeight"] == null ? null : (FontWeight?)ReadWeight(CorePlugin.Required<string>(data, "fontWeight"));
                var italic = data["italic"] == null ? null : (bool?)CorePlugin.Required<bool>(data, "italic");

                model.FontFamily = family;
                model.FontSize = size;
                model.FontWeight = weight;
                model.Italic = italic;
            });
    }

    static double ValidateSize(double value) =>
        value is >= MinFontSize and <= MaxFontSize
            ? value
            : throw new JsonException($"Expected 'fontSize' between {MinFontSize} and {MaxFontSize}.");

    static string WriteWeight(FontWeight weight) => weight switch {
        Avalonia.Media.FontWeight.Light => "light",
        Avalonia.Media.FontWeight.Normal => "normal",
        Avalonia.Media.FontWeight.Medium => "medium",
        Avalonia.Media.FontWeight.SemiBold => "semibold",
        Avalonia.Media.FontWeight.Bold => "bold",
        Avalonia.Media.FontWeight.ExtraBold => "extrabold",
        _ => throw new JsonException("Invalid font weight.")
    };

    static FontWeight ReadWeight(string value) => value switch {
        "light" => Avalonia.Media.FontWeight.Light,
        "normal" => Avalonia.Media.FontWeight.Normal,
        "medium" => Avalonia.Media.FontWeight.Medium,
        "semibold" => Avalonia.Media.FontWeight.SemiBold,
        "bold" => Avalonia.Media.FontWeight.Bold,
        "extrabold" => Avalonia.Media.FontWeight.ExtraBold,
        _ => throw new JsonException("Invalid font weight.")
    };
}

internal sealed class TypographyRuntime : Decorator, IModifierRuntime<TypographyModifier> {
    readonly BrushResolver _resolver = new();
    internal BrushResolver PaintSlot => _resolver;
    BrushBinding? _binding;

    public Decorator Mount(TypographyModifier model, ModifierContext context) {
        _resolver.Services = context.Services;
        _binding = new(model.ForegroundModel, context.Element, UpdateForeground, this);
        return this;
    }

    public void Update(TypographyModifier model) {
        if (!string.IsNullOrWhiteSpace(model.FontFamily))
            TextStyle.SetFontFamily(this, new FontFamily(model.FontFamily));
        else
            ClearValue(TextStyle.FontFamilyProperty);

        if (model.FontSize is { } size)
            TextStyle.SetFontSize(this, size);
        else
            ClearValue(TextStyle.FontSizeProperty);

        if (model.FontWeight is { } weight)
            TextStyle.SetFontWeight(this, weight);
        else
            ClearValue(TextStyle.FontWeightProperty);

        if (model.Italic is { } italic)
            TextStyle.SetFontStyle(this, italic ? FontStyle.Italic : FontStyle.Normal);
        else
            ClearValue(TextStyle.FontStyleProperty);
    }

    void UpdateForeground() => UpdateForeground(Bounds.Size);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateForeground(Bounds.Size);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _resolver.Resolve(null, default);
        ClearValue(TextStyle.ForegroundProperty);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _binding?.Value is ImageSpec)
            UpdateForeground(arranged);
        return arranged;
    }

    void UpdateForeground(Size size) {
        if (VisualRoot == null || _binding?.Value is not { } foreground) {
            _resolver.Resolve(null, default);
            ClearValue(TextStyle.ForegroundProperty);
            return;
        }
        var brush = _resolver.Resolve(foreground, size);
        if (brush != null)
            TextStyle.SetForeground(this, brush);
        else
            ClearValue(TextStyle.ForegroundProperty);
    }

    public void Unmount() {
        ClearValue(TextStyle.FontFamilyProperty);
        ClearValue(TextStyle.FontSizeProperty);
        ClearValue(TextStyle.FontWeightProperty);
        ClearValue(TextStyle.FontStyleProperty);
        ClearValue(TextStyle.ForegroundProperty);
        _binding?.Dispose();
        _binding = null;
        _resolver.Dispose();
    }
}

internal sealed class TypographyInspector : AppearanceInspector<TypographyModifier> {
    static readonly FontWeight?[] Weights = [
        null, FontWeight.Light, FontWeight.Normal, FontWeight.Medium,
        FontWeight.SemiBold, FontWeight.Bold, FontWeight.ExtraBold
    ];
    static readonly string[] WeightLabels = ["默认", "细体", "常规", "中等", "半粗", "粗体", "特粗"];
    static readonly bool?[] Italics = [null, false, true];
    static readonly string[] ItalicLabels = ["默认", "正体", "斜体"];
    static readonly Lazy<string[]> SystemFontNames = new(static () =>
        ["", .. FontManager.Current.SystemFonts.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);

    internal static (Control, Action<string>) EditFont(string initial, Action<string> commit, IServiceProvider? services) {
        var names = SystemFontNames.Value;
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, "字体");
        void Sync(string name) {
            var index = Array.FindIndex(names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0) {
                index = names.Length;
                names = [.. names, name];
            }
            if (box.Items.Count != names.Length)
                box.ItemsSource = names.Select(n => n.Length == 0 ? "默认" : n).ToArray();
            box.SelectedIndex = index;
        }
        Sync(initial);
        box.SelectionChanged += (_, _) => {
            if (box.SelectedIndex >= 0) commit(names[box.SelectedIndex]);
        };
        return (box, Sync);
    }

    readonly Decorator _font = new();
    readonly TextBox _size = new() { PlaceholderText = "默认" };
    readonly ComboBox _weight = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = WeightLabels };
    readonly ComboBox _italic = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ItalicLabels };
    readonly BrushEditor _foreground = new() { ResolveSlot = static view => (view as TypographyRuntime)?.PaintSlot };

    public TypographyInspector() {
        AutomationProperties.SetName(_size, "字号（DIP）");
        AutomationProperties.SetName(_weight, "字重");
        AutomationProperties.SetName(_italic, "字形");
        AutomationProperties.SetName(_foreground, "文字画刷");

        void ApplySize() {
            if (Editing is not { } target)
                return;
            if (string.IsNullOrWhiteSpace(_size.Text))
                target.FontSize = null;
            else if (double.TryParse(_size.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
                     value is >= TypographyModifier.MinFontSize and <= TypographyModifier.MaxFontSize)
                target.FontSize = value;
            _size.Text = target.FontSize?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        }
        _size.LostFocus += (_, _) => ApplySize();
        _size.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            if (e.Key == Key.Enter)
                ApplySize();
            else if (Editing is { } target)
                _size.Text = target.FontSize?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            _size.SelectAll();
        };

        _weight.SelectionChanged += (_, _) => {
            if (Editing is { } target && _weight.SelectedIndex >= 0)
                target.FontWeight = Weights[_weight.SelectedIndex];
        };
        _italic.SelectionChanged += (_, _) => {
            if (Editing is { } target && _italic.SelectedIndex >= 0)
                target.Italic = Italics[_italic.SelectedIndex];
        };

        _foreground.Bind(BrushEditor.ValueProperty, new Binding(nameof(TypographyModifier.Foreground)) { Mode = BindingMode.TwoWay });

        Content = new StackPanel {
            Spacing = 8,
            Children = {
                _font,
                InspectorFieldPair.Create(_size, _weight, "字号（DIP）", "字重"),
                InspectorFieldPair.Create(_italic, _foreground, "字形", "文字颜色")
            }
        };
    }

    public override void Mount(TypographyModifier target, InspectorContext context) {
        base.Mount(target, context);
        _font.Child = context.EditFields(target, TypographyModifier.FontFamilyField);
        _foreground.Model = target.ForegroundModel;
        _foreground.Context = context;
        _foreground.ResolveTarget = host => host.GetLayer(target);
    }

    protected override void Detach() {
        _font.Child = null;
        _foreground.Context = null;
        _foreground.Model = null;
        _foreground.ResolveTarget = null;
    }

    protected override void ShowValues(TypographyModifier target) {
        _size.Text = target.FontSize?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _weight.SelectedIndex = Array.IndexOf(Weights, target.FontWeight);
        _italic.SelectedIndex = Array.IndexOf(Italics, target.Italic);
    }
}
