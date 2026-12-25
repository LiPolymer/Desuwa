using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Editor;

public partial class InspectorHeader : UserControl {
    string _committedName = string.Empty;

    public InspectorHeader() => InitializeComponent();

    static string DisplayName(Element element, PluginRegistry registry) {
        var entry = registry[element];
        return element.Parent == null
            ? "场景"
            : element is PrefabElement
                ? "预置"
                : entry.Catalog?.Name ?? entry.Id;
    }

    internal void ShowElement(Element element, PluginRegistry registry) {
        DataContext = element;
        _committedName = element.Name;
        bool isRoot = element.Parent == null;
        LockButton.IsVisible = !isRoot;
        EnableButton.IsVisible = !isRoot;
        var path = new Stack<string>();
        path.Push(DisplayName(element, registry));
        for (var parent = element.Parent as Element; parent != null; parent = parent.Parent as Element)
            path.Push(string.IsNullOrWhiteSpace(parent.Name) ? DisplayName(parent, registry) : parent.Name);
        PathLabel.Text = string.Join("  ›  ", path);
    }

    void OnNameBoxKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key is not (Key.Enter or Key.Escape) || DataContext is not Element element)
            return;
        e.Handled = true;
        if (e.Key == Key.Escape) {
            NameBox.Text = _committedName;
            element.Name = _committedName;
        } else {
            _committedName = NameBox.Text ?? string.Empty;
        }
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
    }

    void OnToggleLockedClick(object? sender, RoutedEventArgs e) {
        if (DataContext is Element element && element.Parent != null)
            element.IsLocked = !element.IsLocked;
    }

    void OnToggleEnabledClick(object? sender, RoutedEventArgs e) {
        if (DataContext is Element element && element.Parent != null)
            element.IsEnabled = !element.IsEnabled;
    }
}
