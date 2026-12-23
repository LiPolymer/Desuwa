using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

internal sealed class ArrangementPicker : Grid {
    readonly IContainer _container;
    readonly ComboBox _choices = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "当前布局不可用" };

    internal ArrangementPicker(EditorWorkspace workspace, PluginRegistry registry, IContainer container) {
        _container = container;
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        ColumnSpacing = 10;
        Children.Add(new TextBlock { Text = "子项布局", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        SetColumn(_choices, 1);
        AutomationProperties.SetName(_choices, "子项布局");
        Children.Add(_choices);
        foreach (var entry in registry.Registrations) {
            if (entry is ArrangementRegistration { ArrangementName: { } name })
                _choices.Items.Add(new ComboBoxItem { Content = name, Tag = entry });
        }
        _choices.IsEnabled = _choices.Items.Count > 0;
        _choices.GotFocus += (_, _) => workspace.Focus(null);
        _choices.SelectionChanged += (_, _) => {
            if (_choices.SelectedItem is ComboBoxItem { Tag: ArrangementRegistration entry } &&
                entry.ModelType != container.Arrangement.GetType())
                workspace.EditStructure(() => registry.SelectArrangement(container, entry));
        };
    }

    internal void Refresh() {
        var type = _container.Arrangement.GetType();
        if (_choices.SelectedItem is ComboBoxItem { Tag: ArrangementRegistration current } && current.ModelType == type)
            return;
        foreach (var item in _choices.Items) {
            if (item is ComboBoxItem { Tag: ArrangementRegistration entry } && entry.ModelType == type) {
                _choices.SelectedItem = item;
                return;
            }
        }
        // A recovery layout is preserved until the user explicitly chooses a replacement.
        _choices.SelectedIndex = -1;
    }
}
