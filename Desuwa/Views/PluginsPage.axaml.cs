using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

public partial class PluginsPage : UserControl {
    readonly PageContext? _pageContext;
    readonly Dictionary<string, Control> _settingsCache = new(StringComparer.Ordinal);
    PluginsViewModel? _vm;
    bool _installing;

    public PluginsPage() : this(null) { }

    internal PluginsPage(PageContext? pageContext) {
        _pageContext = pageContext;
        InitializeComponent();
        FilterTabs.SelectedItem = FilterAllItem;
        DetailTabs.SelectedItem = OverviewTabItem;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    void OnFilterTabSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (_vm == null || e.SelectedItem is not FANavigationViewItem item || item.Tag is not string raw)
            return;
        if (int.TryParse(raw, out int index))
            _vm.FilterMode = index;
    }

    void OnDetailTabSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        if (_vm == null || e.SelectedItem is not FANavigationViewItem item || item.Tag is not string raw)
            return;
        if (int.TryParse(raw, out int index))
            _vm.DetailTabIndex = index;
    }

    protected override void OnDataContextChanged(EventArgs e) {
        base.OnDataContextChanged(e);
        if (_vm != null)
            _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as PluginsViewModel;
        if (_vm != null) {
            _vm.PropertyChanged += OnVmPropertyChanged;
            SyncPluginSettingsHost();
        }
    }

    void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(PluginsViewModel.FilterMode) && _vm?.FilterMode == 0)
            FilterTabs.SelectedItem = FilterAllItem;
        if (e.PropertyName is nameof(PluginsViewModel.SelectedPlugin) or nameof(PluginsViewModel.DetailTabIndex)) {
            SyncDetailTabSelection();
            SyncPluginSettingsHost();
        }
    }

    void SyncDetailTabSelection() {
        if (_vm == null) return;
        var target = _vm.DetailTabIndex switch {
            1 => SettingsTabItem,
            2 => DependenciesTabItem,
            3 => ErrorTabItem,
            4 => InspectionTabItem,
            _ => OverviewTabItem
        };
        if (DetailTabs.SelectedItem != target)
            DetailTabs.SelectedItem = target;
    }

    void SyncPluginSettingsHost() {
        if (_vm?.SelectedPlugin is not { HasSettings: true } plugin || !_vm.IsSettingsTab || _pageContext == null) {
            PluginSettingsHost.Content = null;
            return;
        }
        if (_settingsCache.TryGetValue(plugin.Id, out var cached)) {
            PluginSettingsHost.Content = cached;
            return;
        }
        var factory = _pageContext.Registry.FindPluginSettings(plugin.Id);
        if (factory == null) {
            PluginSettingsHost.Content = null;
            return;
        }
        try {
            var control = factory(_pageContext.WithEnvironment(_pageContext.Registry.FindEnvironment(plugin.Id)));
            _settingsCache[plugin.Id] = control;
            PluginSettingsHost.Content = control;
        } catch (Exception ex) {
            PluginSettingsHost.Content = new TextBlock {
                Text = $"无法加载插件设置界面：{ex.Message}",
                TextWrapping = TextWrapping.Wrap
            };
        }
    }

    async void OnInstallZipClick(object? sender, RoutedEventArgs e) {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null)
            return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择插件压缩包 (.zip)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Desuwa 插件包") { Patterns = ["*.zip"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            await InstallZipWithConfirmationAsync(path);
    }

    void OnDragOver(object? sender, DragEventArgs e) {
        e.Handled = true;
        e.DragEffects = !_installing && _vm?.CanManage == true && e.DataTransfer.Contains(DataFormat.File)
            ? e.DragEffects & DragDropEffects.Copy
            : DragDropEffects.None;
    }

    async void OnDrop(object? sender, DragEventArgs e) {
        e.Handled = true;
        var path = e.DataTransfer.TryGetFiles()?
            .Select(static f => f.TryGetLocalPath())
            .FirstOrDefault(static p => !string.IsNullOrWhiteSpace(p) && p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(path))
            await InstallZipWithConfirmationAsync(path);
    }

    async Task InstallZipWithConfirmationAsync(string zipPath) {
        if (_installing || _vm is not { CanManage: true } vm || _pageContext?.Owner is not { } owner) return;
        _installing = true;
        var token = _pageContext.Lifetime;
        string? copy = null;
        try {
            copy = await Task.Run(() => vm.Store.CopyPackageAsync(zipPath, token), token);
            var manifest = await Task.Run(() => vm.Store.InspectAsync(copy, token), token);
            var details = await Task.Run(() => vm.DescribeInstall(manifest), token);
            token.ThrowIfCancellationRequested();
            var dialog = new FAContentDialog {
                Title = $"安装插件「{manifest.Name}」？",
                Content = new StackPanel {
                    Spacing = 8,
                    MaxWidth = 420,
                    Children = {
                        new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = manifest.Description ?? "无描述", TextWrapping = TextWrapping.Wrap, Opacity = 0.85 },
                        new TextBlock {
                            Text = "注意：外部插件将运行在 Desuwa 进程内，请仅安装来自可信来源的插件。",
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12,
                            Opacity = 0.75
                        }
                    }
                },
                PrimaryButtonText = "安装",
                CloseButtonText = "取消",
                DefaultButton = FAContentDialogButton.Primary
            };
            if (await dialog.ShowAsync(owner) != FAContentDialogResult.Primary) return;
            await vm.StageAsync(copy, manifest, token);
        } catch (OperationCanceledException) {
            vm.StatusMessage = "已取消安装。";
        } catch (Exception ex) when (PluginInstallStore.StorageError(ex)) {
            vm.StatusMessage = $"无法暂存插件：{ex.Message}";
        } finally {
            _installing = false;
            try { if (copy != null) File.Delete(copy); }
            catch (Exception ex) when (PluginInstallStore.StorageError(ex)) { vm.StatusMessage = $"无法清理临时包：{ex.Message}"; }
        }
    }

    void OnShowLogsClick(object? sender, RoutedEventArgs e) {
        if (_vm?.SelectedPlugin is not { } plugin || _pageContext?.Owner.DataContext is not MainViewModel main) return;
        main.Diagnostics.Logs.ShowPlugin(plugin.Id);
        main.Diagnostics.ShowingLogs = true;
        _pageContext.Navigate(HostShellPlugin.DiagnosticsPageId);
    }

    async void OnShowContributionsClick(object? sender, RoutedEventArgs e) {
        if (_vm?.SelectedPlugin is not { HasContributions: true } plugin || _pageContext?.Owner is not { } owner)
            return;

        var panel = new StackPanel { Spacing = 14 };
        foreach (var group in plugin.ContributionGroups) {
            var groupPanel = new StackPanel { Spacing = 4 };
            groupPanel.Children.Add(new TextBlock {
                Text = group.Header,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Margin = new Avalonia.Thickness(0, 0, 0, 2)
            });
            foreach (var item in group.Items) {
                bool sameNameAndId = string.Equals(item.Name, item.Id, StringComparison.Ordinal);
                var row = new Grid {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 12
                };
                row.Children.Add(new TextBlock {
                    Text = item.Name,
                    FontSize = 13,
                    FontFamily = sameNameAndId ? new FontFamily("Cascadia Code, Consolas, monospace") : FontFamily.Default,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });
                if (!sameNameAndId) {
                    var idText = new TextBlock {
                        Text = item.Id,
                        FontSize = 12,
                        Opacity = 0.65,
                        FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                    };
                    Grid.SetColumn(idText, 1);
                    row.Children.Add(idText);
                }
                groupPanel.Children.Add(row);
            }
            panel.Children.Add(groupPanel);
        }

        await new FAContentDialog {
            Title = $"{plugin.Name} · 注册内容",
            Content = new ScrollViewer {
                MaxHeight = 420,
                MinWidth = 420,
                Padding = new Avalonia.Thickness(0, 0, 12, 0),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = panel
            },
            CloseButtonText = "关闭"
        }.ShowAsync(owner);
    }

    async void OnCopyPluginIdClick(object? sender, RoutedEventArgs e) {
        if (_vm?.SelectedPlugin is not { } plugin)
            return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
            await clipboard.SetTextAsync(plugin.Id);
    }
}
