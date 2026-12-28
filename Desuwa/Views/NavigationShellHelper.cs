using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal static class NavigationShellHelper {
    internal static FANavigationViewItem CreateItem(string title, string tag, FAIconSource iconSource) {
        var item = new FANavigationViewItem {
            Content = title,
            Tag = tag,
            IconSource = iconSource
        };
        ToolTip.SetTip(item, title);
        TextOptions.SetTextRenderingMode(item, TextRenderingMode.Antialias);
        return item;
    }

    internal static FAIconSource ResolveIconSource(
        string id,
        IconSize iconSize,
        Icon fallbackIcon,
        bool selected,
        Func<bool, Control?> createIcon,
        ISet<string> failedIcons,
        Action<string, Exception> onError) {
        Control? icon = null;
        if (!failedIcons.Contains(id)) {
            try {
                icon = createIcon(selected);
            } catch (Exception ex) {
                failedIcons.Add(id);
                onError(id, ex);
            }
        }
        if (icon is FluentIcon fi) {
            return new FluentIconSource {
                Icon = fi.Icon,
                IconSize = iconSize,
                IconVariant = fi.IconVariant
            };
        }
        if (icon is PathIcon pi && pi.Data != null)
            return new FAPathIconSource { Data = pi.Data };

        return new FluentIconSource {
            Icon = fallbackIcon,
            IconSize = iconSize,
            IconVariant = selected ? IconVariant.Filled : IconVariant.Regular
        };
    }

    internal static void UpdateSelectionIcons<TPage>(
        IReadOnlyDictionary<string, (TPage Page, FANavigationViewItem Item)> navItems,
        string selectedId,
        Func<TPage, bool, FAIconSource> resolveIcon) {
        foreach (var (id, (page, item)) in navItems) {
            bool isSelected = string.Equals(id, selectedId, StringComparison.Ordinal);
            if (item.IconSource is FluentIconSource fluent)
                fluent.IconVariant = isSelected ? IconVariant.Filled : IconVariant.Regular;
            else
                item.IconSource = resolveIcon(page, isSelected);
        }
    }
}
