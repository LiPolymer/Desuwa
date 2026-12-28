using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;

namespace Desuwa.Views;

public partial class MainWindow : FAAppWindow {
    readonly ILogger _log = AppLogging.CreateLogger<MainWindow>();
    readonly Dictionary<string, (PageRegistration Page, FANavigationViewItem Item)> _navItems = new(StringComparer.Ordinal);
    readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    readonly CancellationTokenSource _lifetime = new();
    PluginRegistry? _registry;
    IServiceProvider? _services;
    string? _currentPageId;

    public MainWindow() {
        InitializeComponent();
        TitleBar.ExtendsContentIntoTitleBar = true;
        TitleBar.Height = 44;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragOver);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, OnDragLeave);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    internal void InitializePages(PluginRegistry registry, IServiceProvider services) {
        _registry = registry;
        _services = services;
        _navItems.Clear();
        _pageCache.Clear();
        Navigation.MenuItems.Clear();
        Navigation.FooterMenuItems.Clear();

        foreach (var page in registry.Pages) {
            var item = new FANavigationViewItem {
                Content = page.Title,
                Tag = page.Id,
                IconSource = ResolveIconSource(page, selected: false)
            };
            ToolTip.SetTip(item, page.Title);
            TextOptions.SetTextRenderingMode(item, TextRenderingMode.Antialias);
            _navItems[page.Id] = (page, item);

            if (page.Placement == PagePlacement.Footer)
                Navigation.FooterMenuItems.Add(item);
            else
                Navigation.MenuItems.Add(item);
        }

        if (_navItems.ContainsKey(HostShellPlugin.GalleryPageId))
            NavigateTo(HostShellPlugin.GalleryPageId);
        else if (registry.Pages.Count > 0)
            NavigateTo(registry.Pages[0].Id);
        _log.LogDebug("Initialized {Count} navigation page(s).", _navItems.Count);
    }

    internal void NavigateTo(string pageId) {
        if (_navItems.TryGetValue(pageId, out var entry))
            Navigation.SelectedItem = entry.Item;
    }

    internal void ShowGallery() => NavigateTo(HostShellPlugin.GalleryPageId);

    protected override void OnClosed(EventArgs e) {
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    void OnDragOver(object? sender, DragEventArgs e) {
        e.Handled = true;
        if (DataContext is not MainViewModel model) {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        bool gallery = _currentPageId == HostShellPlugin.GalleryPageId;
        bool assets = _currentPageId == HostShellPlugin.AssetsPageId && model.Assets.IsManagedVisible;
        if (!gallery && !assets) {
            e.DragEffects = DragDropEffects.None;
            model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
            return;
        }
        bool busy = assets ? model.Assets.IsBusy : model.Gallery.IsBusy;
        e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File)
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        model.Assets.IsDragOver = assets && e.DragEffects != DragDropEffects.None;
        model.Gallery.IsDragOver = gallery && e.DragEffects != DragDropEffects.None;
    }

    void OnDragLeave(object? sender, DragEventArgs e) {
        if (DataContext is MainViewModel model)
            model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
    }

    async void OnDrop(object? sender, DragEventArgs e) {
        OnDragOver(sender, e);
        if (DataContext is not MainViewModel model)
            return;
        model.Gallery.IsDragOver = model.Assets.IsDragOver = false;
        if (e.DragEffects == DragDropEffects.None)
            return;
        bool assets = _currentPageId == HostShellPlugin.AssetsPageId && model.Assets.IsManagedVisible;
        bool gallery = _currentPageId == HostShellPlugin.GalleryPageId;
        if (!assets && !gallery)
            return;
        // The transfer belongs to the drag source and expires when this event returns.
        string[] paths;
        try {
            paths = e.DataTransfer.TryGetFiles()?
                .Select(static file => file.TryGetLocalPath())
                .Where(static path => !string.IsNullOrEmpty(path))
                .Cast<string>()
                .ToArray() ?? [];
        } catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) {
            if (assets)
                model.Assets.ReportDropError($"无法读取拖入的文件：{ex.Message}");
            else
                model.Gallery.ReportDropError($"无法读取拖入的文件：{ex.Message}");
            return;
        }
        if (paths.Length == 0)
            return;
        if (assets) {
            await model.Assets.DropAsync(paths);
        } else {
            ShowGallery();
            await model.Gallery.DropAsync(paths);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty) {
            // A compositor without Mica can fall back to plain transparency.
            if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
                Background = Brushes.Transparent;
            else
                ClearValue(BackgroundProperty);
        }
    }

    void OnSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (e.SelectedItem is not FANavigationViewItem selectedItem || selectedItem.Tag is not string pageId)
            return;

        foreach (var (id, (page, item)) in _navItems) {
            bool isSelected = id == pageId;
            if (item.IconSource is FluentIconSource fluent)
                fluent.IconVariant = isSelected ? IconVariant.Filled : IconVariant.Regular;
            else
                item.IconSource = ResolveIconSource(page, isSelected);
        }

        if (_registry == null || _services == null || !_navItems.TryGetValue(pageId, out var target))
            return;

        _currentPageId = pageId;
        if (target.Page.KeepAlive && _pageCache.TryGetValue(pageId, out var cached)) {
            Navigation.Content = cached;
            return;
        }

        try {
            var context = new PageContext(_services, this, _registry, NavigateTo, _lifetime.Token, _registry.FindEnvironment(target.Page.PluginId));
            var content = target.Page.CreateContent(context);
            if (target.Page.KeepAlive)
                _pageCache[pageId] = content;
            Navigation.Content = content;
        } catch (Exception ex) {
            _log.LogError(ex, "Failed to load navigation page '{PageId}' ({Title}).", pageId, target.Page.Title);
            Navigation.Content = new Border {
                Padding = new Thickness(32, 24),
                Child = new StackPanel {
                    Spacing = 8,
                    Children = {
                        new TextBlock { Text = $"无法加载页面「{target.Page.Title}」", FontSize = 18, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 }
                    }
                }
            };
        }
    }

    readonly HashSet<string> _failedIcons = new(StringComparer.Ordinal);

    internal FAIconSource ResolveIconSource(PageRegistration page, bool selected) {
        Control? icon = null;
        if (!_failedIcons.Contains(page.Id)) {
            try { icon = page.CreateIcon(selected); }
            catch (Exception ex) {
                _failedIcons.Add(page.Id);
                CrashReporter.Capture(ex, $"Plugin icon: {page.PluginId} / {page.Id}", fatal: false);
            }
        }
        if (icon is FluentIcon fi) {
            return new FluentIconSource {
                Icon = fi.Icon,
                IconSize = fi.IconSize,
                IconVariant = fi.IconVariant
            };
        }
        if (icon is PathIcon pi && pi.Data != null)
            return new FAPathIconSource { Data = pi.Data };

        return new FluentIconSource {
            Icon = FluentIcons.Common.Icon.Apps,
            IconSize = IconSize.Size20,
            IconVariant = selected ? IconVariant.Filled : IconVariant.Regular
        };
    }
}
