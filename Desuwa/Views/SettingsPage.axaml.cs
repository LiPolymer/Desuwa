using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;

namespace Desuwa.Views;

public partial class SettingsPage : UserControl {
    readonly PageContext? _pageContext;
    readonly ILogger _log = AppLogging.CreateLogger<SettingsPage>();
    readonly Dictionary<string, (SettingsPageRegistration Page, FANavigationViewItem Item)> _navItems = new(StringComparer.Ordinal);
    readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    readonly HashSet<string> _failedIcons = new(StringComparer.Ordinal);

    public SettingsPage() : this(null) { }

    internal SettingsPage(PageContext? pageContext) {
        _pageContext = pageContext;
        InitializeComponent();
        BuildNavigation();
    }

    void BuildNavigation() {
        SettingsNav.MenuItems.Clear();
        SettingsNav.FooterMenuItems.Clear();
        _navItems.Clear();

        var pages = _pageContext?.Registry.SettingsPages;
        if (pages == null || pages.Count == 0)
            return;

        bool addedPluginHeader = false;
        foreach (var page in pages) {
            var item = new FANavigationViewItem {
                Content = page.Title,
                Tag = page.Id,
                IconSource = ResolveIconSource(page, selected: false)
            };
            ToolTip.SetTip(item, page.Title);
            TextOptions.SetTextRenderingMode(item, TextRenderingMode.Antialias);
            _navItems[page.Id] = (page, item);

            switch (page.Placement) {
                case SettingsPagePlacement.Primary:
                    SettingsNav.MenuItems.Add(item);
                    break;
                case SettingsPagePlacement.Plugin:
                    if (!addedPluginHeader) {
                        SettingsNav.MenuItems.Add(new FANavigationViewItemSeparator());
                        SettingsNav.MenuItems.Add(new FANavigationViewItemHeader { Content = "插件" });
                        addedPluginHeader = true;
                    }
                    SettingsNav.MenuItems.Add(item);
                    break;
                case SettingsPagePlacement.Footer:
                    SettingsNav.FooterMenuItems.Add(item);
                    break;
            }
        }

        if (_navItems.TryGetValue(HostShellPlugin.GeneralSettingsId, out var general))
            SettingsNav.SelectedItem = general.Item;
        else if (_navItems.TryGetValue(pages[0].Id, out var first))
            SettingsNav.SelectedItem = first.Item;
    }

    void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (e.SelectedItem is not FANavigationViewItem selectedItem || selectedItem.Tag is not string pageId)
            return;

        foreach (var (id, (page, item)) in _navItems) {
            bool isSelected = id == pageId;
            if (item.IconSource is FluentIconSource fluent)
                fluent.IconVariant = isSelected ? IconVariant.Filled : IconVariant.Regular;
            else
                item.IconSource = ResolveIconSource(page, isSelected);
        }

        ShowPage(pageId);
    }

    internal void SelectSection(string pageId) {
        if (_navItems.TryGetValue(pageId, out var entry))
            SettingsNav.SelectedItem = entry.Item;
    }

    void ShowPage(string pageId) {
        if (_pageContext == null || !_navItems.TryGetValue(pageId, out var entry)) {
            PageTitle.Text = "";
            PageHost.Content = null;
            return;
        }

        PageTitle.Text = entry.Page.Title;
        ContentScroll.Offset = default;
        if (entry.Page.KeepAlive && _pageCache.TryGetValue(pageId, out var cached)) {
            PageHost.Content = cached;
            return;
        }

        try {
            var scopedContext = _pageContext.WithEnvironment(_pageContext.Registry.FindEnvironment(entry.Page.PluginId));
            var content = entry.Page.CreateContent(scopedContext);
            if (entry.Page.KeepAlive)
                _pageCache[pageId] = content;
            PageHost.Content = content;
        } catch (Exception ex) {
            _log.LogError(ex, "Failed to load settings page '{PageId}' ({Title}).", pageId, entry.Page.Title);
            PageHost.Content = new TextBlock {
                Text = $"无法加载设置页「{entry.Page.Title}」：{ex.Message}",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.85
            };
        }
    }

    FAIconSource ResolveIconSource(SettingsPageRegistration page, bool selected) {
        Control? icon = null;
        if (!_failedIcons.Contains(page.Id)) {
            try { icon = page.CreateIcon(selected); }
            catch (Exception ex) {
                _failedIcons.Add(page.Id);
                _log.LogWarning(ex, "Failed to create icon for settings page '{PageId}'.", page.Id);
            }
        }
        if (icon is FluentIcon fi) {
            return new FluentIconSource {
                Icon = fi.Icon,
                IconSize = IconSize.Size16,
                IconVariant = fi.IconVariant
            };
        }
        if (icon is PathIcon pi && pi.Data != null)
            return new FAPathIconSource { Data = pi.Data };

        return new FluentIconSource {
            Icon = Icon.PlugConnected,
            IconSize = IconSize.Size16,
            IconVariant = selected ? IconVariant.Filled : IconVariant.Regular
        };
    }
}
