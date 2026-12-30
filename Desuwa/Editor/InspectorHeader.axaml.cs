using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Prefabs;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

public partial class InspectorHeader : UserControl {
    string _committedName = string.Empty;

    public InspectorHeader() => InitializeComponent();

    internal static string DisplayName(Element element, PluginRegistry registry) =>
        element.Parent == null ? "场景" : registry.CatalogFor(element)?.Name ??
            (element is PrefabElement ? "预置" : registry[element].Id);

    internal void ShowElement(Element element, PluginRegistry registry, Action<PonderDefinition>? onOpenPonder = null) {
        DataContext = element;
        _committedName = element.Name;
        bool isRoot = element.Parent == null;
        LockButton.IsVisible = !isRoot;
        EnableButton.IsVisible = !isRoot;
        var ponders = element is PrefabElement ? [] : registry[element].Ponders;
        if (onOpenPonder != null && ponders.Count > 0) {
            var menu = new FAMenuFlyout();
            for (int i = 0; i < ponders.Count; i++) {
                var ponder = ponders[i];
                var item = new FAMenuFlyoutItem {
                    Text = ponders.Count == 1 ? "寻思" : $"寻思：{ponder.Title}",
                    IconSource = new FluentIconSource { Icon = Icon.Lightbulb }
                };
                item.Click += (_, _) => {
                    menu.Hide();
                    onOpenPonder(ponder);
                };
                menu.Items.Add(item);
            }
            MoreButton.Flyout = menu;
            MoreButton.IsVisible = true;
        } else {
            MoreButton.Flyout = null;
            MoreButton.IsVisible = false;
        }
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
