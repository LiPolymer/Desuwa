using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin;

public static partial class CoreProperties {
    static readonly TimeZoneInfo[] TimeZones = [
        TimeZoneInfo.Local,
        .. TimeZoneInfo.GetSystemTimeZones().Where(static zone => zone.Id != TimeZoneInfo.Local.Id)
    ];

    static readonly string[] TimeZoneLabels = TimeZones
        .Select(static (zone, index) => index == 0 ? $"本地时区 · {zone.DisplayName}" : zone.DisplayName)
        .ToArray();

    /// <summary>System time zone ID property with a localized <see cref="ComboBox"/> editor.</summary>
    public static PropertyType<string> TimeZone { get; } = Properties.Text
        .NonEmpty()
        .WithValidator(static id => TimeZoneInfo.TryFindSystemTimeZoneById(id, out _))
        .WithEditor(CreateTimeZoneEditor);

    static Control CreateTimeZoneEditor(IPropertyBinding<string> binding, EditorBuildContext context) {
        var combo = new ComboBox {
            ItemsSource = TimeZoneLabels,
            PlaceholderText = "— 混合值 —",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !binding.IsReadOnly,
            ItemTemplate = new FuncDataTemplate<object?>((_, _) => {
                var text = new TextBlock {
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
                };
                text.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding());
                text.Bind(ToolTip.TipProperty, new Avalonia.Data.Binding());
                return text;
            })
        };

        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                combo.SelectedIndex = binding.IsMixed
                    ? -1
                    : Array.FindIndex(TimeZones, z => z.Id == binding.Value);
            } finally {
                syncing = false;
            }
        }

        combo.SelectionChanged += (_, _) => {
            if (syncing || combo.SelectedIndex < 0) return;
            binding.Set(TimeZones[combo.SelectedIndex].Id);
        };
        binding.Changed += Sync;
        Sync();
        return combo;
    }
}
