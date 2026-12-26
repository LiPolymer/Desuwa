using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Styling;

namespace Desuwa.CorePlugin.Controls;

internal readonly record struct SegmentedOption(string Label, Func<Control> IconFactory);

internal sealed class SegmentedChoice : Decorator {
    readonly TabStrip _strip = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        MinHeight = 0,
        ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Rows = 1 })
    };
    bool _refreshing;

    internal event Action<int>? SelectionChanged;

    internal int SelectedIndex {
        get => _strip.SelectedIndex;
        set {
            if (_strip.SelectedIndex == value)
                return;
            _refreshing = true;
            try {
                _strip.SelectedIndex = value;
            } finally {
                _refreshing = false;
            }
        }
    }

    internal SegmentedChoice(IReadOnlyList<SegmentedOption> options) {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Child = _strip;
        _strip.SelectionChanged += (_, _) => {
            if (!_refreshing && _strip.SelectedIndex >= 0)
                SelectionChanged?.Invoke(_strip.SelectedIndex);
        };
        ApplyTheme();
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        SetOptions(options);
    }

    internal void SetOptions(IReadOnlyList<SegmentedOption> options) {
        int previous = _strip.SelectedIndex;
        _refreshing = true;
        try {
            _strip.Items.Clear();
            foreach (var option in options) {
                var icon = option.IconFactory();
                icon.Margin = new Thickness(0, 0, 0, 2);
                var item = new TabStripItem {
                    Content = icon,
                    MinHeight = 32,
                    Height = 32,
                    Padding = new Thickness(6, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(item, option.Label);
                AutomationProperties.SetName(item, option.Label);
                _strip.Items.Add(item);
            }
            if (previous >= 0 && previous < options.Count)
                _strip.SelectedIndex = previous;
        } finally {
            _refreshing = false;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        ApplyTheme();
    }

    void ApplyTheme() {
        object? theme = null;
        if (!this.TryFindResource("AlternateTabStripTheme", ActualThemeVariant, out theme))
            Application.Current?.TryFindResource("AlternateTabStripTheme", ActualThemeVariant, out theme);

        if (theme is ControlTheme controlTheme)
            _strip.Theme = controlTheme;
        else
            _strip.ClearValue(ThemeProperty);
    }
}
