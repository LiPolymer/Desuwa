using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin;

public static partial class CoreProperties {
    public const double MaxDip = 65_535;

    static readonly (FontWeight Value, string Id, string Label)[] FontWeightEntries = [
        (Avalonia.Media.FontWeight.Light, "light", "细体"),
        (Avalonia.Media.FontWeight.Normal, "normal", "常规"),
        (Avalonia.Media.FontWeight.Medium, "medium", "中等"),
        (Avalonia.Media.FontWeight.SemiBold, "semiBold", "半粗"),
        (Avalonia.Media.FontWeight.Bold, "bold", "粗体"),
        (Avalonia.Media.FontWeight.ExtraBold, "extraBold", "特粗")
    ];

    static readonly Lazy<string[]> SystemFontNames = new(static () =>
        ["", .. FontManager.Current.SystemFonts
            .Select(static f => f.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)]);

    /// <summary>Shared DIP length property (0..65535 DIP).</summary>
    public static PropertyType<double> Dip { get; } =
        Properties.Length.WithRange(0, MaxDip).WithStep(1, largeStep: 10, dragStep: 1).WithUnit("DIP").WithFormat("0.#");

    /// <summary>Shared corner radius property (0..65535 DIP).</summary>
    public static PropertyType<double> CornerRadius { get; } = Dip;

    /// <summary>Optional font family name with system font picker editor (null = default).</summary>
    public static PropertyType<string?> FontFamily { get; } =
        Properties.Optional(Properties.Text)
            .WithCoerce(static s => string.IsNullOrWhiteSpace(s) ? null : s.Trim())
            .WithEditor(EditFontFamily);

    /// <summary>Curated 6-step font weight property serialized as camelCase strings.</summary>
    public static PropertyType<FontWeight> FontWeight { get; } = CreateFontWeight();

    static PropertyType<FontWeight> CreateFontWeight() {
        var toId = FontWeightEntries.ToDictionary(static e => e.Value, static e => e.Id);
        var fromId = FontWeightEntries.ToDictionary(static e => e.Id, static e => e.Value, StringComparer.Ordinal);
        var choices = FontWeightEntries.Select(static e => new FieldChoice(e.Id, e.Label)).ToImmutableArray();
        return new PropertyType<FontWeight>(
            new PropertyCodec<FontWeight>(
                w => toId.TryGetValue(w, out var id)
                    ? JsonValue.Create(id)
                    : throw new JsonException($"Invalid font weight '{w}'."),
                node => node is JsonValue jv && jv.TryGetValue<string>(out var id) && fromId.TryGetValue(id, out var weight)
                    ? weight
                    : throw new JsonException("Invalid font weight.")),
            new PropertyHints(Choice: new ChoiceHints(choices)),
            validator: w => toId.ContainsKey(w));
    }

    static Control EditFontFamily(IPropertyBinding<string?> binding, EditorBuildContext _) {
        var names = SystemFontNames.Value;
        var box = new ComboBox {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "— 混合值 —",
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };
        AutomationProperties.SetName(box, "字体");
        bool syncing = false;

        void EnsureItems() {
            if (box.Items.Count != names.Length)
                box.ItemsSource = names.Select(static n => n.Length == 0 ? "默认" : n).ToArray();
        }

        void Sync() {
            syncing = true;
            try {
                if (binding.IsMixed) {
                    EnsureItems();
                    box.SelectedIndex = -1;
                    return;
                }
                var current = binding.Value ?? string.Empty;
                var index = Array.FindIndex(names, n => string.Equals(n, current, StringComparison.OrdinalIgnoreCase));
                if (index < 0) {
                    index = names.Length;
                    names = [.. names, current];
                }
                EnsureItems();
                box.SelectedIndex = index;
            } finally {
                syncing = false;
            }
        }

        box.SelectionChanged += (_, _) => {
            if (syncing || box.SelectedIndex < 0) return;
            var picked = names[box.SelectedIndex];
            binding.Set(picked.Length == 0 ? null : picked);
        };
        binding.Changed += Sync;
        Sync();
        return box;
    }
}
