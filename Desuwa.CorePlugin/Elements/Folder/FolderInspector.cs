using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Elements.Folder;

internal static class FolderInspector {
    static readonly FolderViewMode[] ViewModes = Enum.GetValues<FolderViewMode>();

    internal static async Task<string?> PickFolder(TopLevel owner) {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
            Title = "选择文件夹", AllowMultiple = false
        });
        using var folder = folders.FirstOrDefault();
        return folder?.TryGetLocalPath();
    }

    internal static Control BuildPathRow(FolderViewElement target, CancellationToken lifetime) {
        var pathText = new TextBlock {
            Text = target.Path,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(pathText, target.Path);
        AutomationProperties.SetName(pathText, "文件夹路径");

        var browse = new Button { Content = "更改文件夹…" };
        browse.Click += async (_, _) => {
            if (TopLevel.GetTopLevel(browse) is not { } owner)
                return;
            var path = await PickFolder(owner);
            if (path is not null && !lifetime.IsCancellationRequested)
                target.Path = path;
        };

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(FolderViewElement.Path)) {
                pathText.Text = target.Path;
                ToolTip.SetTip(pathText, target.Path);
            }
        }
        target.PropertyChanged += OnChanged;
        lifetime.Register(() => target.PropertyChanged -= OnChanged);

        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        grid.Children.Add(pathText);
        Grid.SetColumn(browse, 1);
        grid.Children.Add(browse);
        FieldHost.Identify(grid, target, FolderViewElement.PathField.Id);
        return grid;
    }

    internal static Control BuildModeGrid(IPropertyBinding<FolderViewMode> binding, CancellationToken lifetime) {
        var list = new ListBox {
            SelectionMode = SelectionMode.Single,
            ItemsSource = ViewModes,
            SelectedItem = binding.IsMixed ? null : binding.Value,
            Padding = new(0),
            Background = Brushes.Transparent,
            ItemsPanel = new FuncTemplate<Panel?>(static () => new UniformGrid { Columns = 3, Rows = 3 }),
            ItemTemplate = new FuncDataTemplate<FolderViewMode>(static (mode, _) => ModeTile(mode))
        };
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) {
            Setters = {
                new Setter(Layoutable.MinWidthProperty, 0.0),
                new Setter(Layoutable.MinHeightProperty, 0.0),
                new Setter(TemplatedControl.PaddingProperty, new Avalonia.Thickness(4, 6)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center)
            }
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "查看方式");

        bool syncing = false;
        list.SelectionChanged += (_, _) => {
            if (!syncing && list.SelectedItem is FolderViewMode mode)
                binding.Set(mode);
        };
        void Sync() {
            syncing = true;
            try { list.SelectedItem = binding.IsMixed ? null : binding.Value; }
            finally { syncing = false; }
        }
        binding.Changed += Sync;
        lifetime.Register(() => binding.Changed -= Sync);

        return list;
    }

    internal static Control BuildDesktopActions(FolderViewElement target, CancellationToken lifetime) {
        var reset = new Button {
            Content = "重置图标位置"
        };
        ToolTip.SetTip(reset, "清除手动顺序和图标位置");
        reset.Click += (_, _) => target.ResetPositions();

        var sortHint = new TextBlock {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Text = "当前按排序结果自动排列图标。选择“手动排列”可调整图标位置。"
        };

        var panel = new StackPanel {
            Spacing = 4,
            Children = { reset, sortHint }
        };

        void Sync() {
            var desktop = target.Mode == FolderViewMode.Desktop;
            var manual = target.Sort == FolderSort.Manual;
            panel.IsVisible = desktop;
            reset.IsVisible = manual;
            reset.IsEnabled = target.Order.Count != 0 || target.Positions.Count != 0;
            sortHint.IsVisible = !manual;
        }
        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is nameof(FolderViewElement.Mode) or nameof(FolderViewElement.Sort)
                or nameof(FolderViewElement.Order) or nameof(FolderViewElement.Positions))
                Sync();
        }
        target.PropertyChanged += OnChanged;
        lifetime.Register(() => target.PropertyChanged -= OnChanged);
        Sync();
        return panel;
    }

    static StackPanel ModeTile(FolderViewMode mode) {
        var (label, symbol) = mode switch {
            FolderViewMode.Desktop => ("桌面", Icon.Desktop),
            FolderViewMode.ExtraLargeIcons => ("超大图标", Icon.Image),
            FolderViewMode.LargeIcons => ("大图标", Icon.Grid),
            FolderViewMode.MediumIcons => ("中等图标", Icon.Grid),
            FolderViewMode.SmallIcons => ("小图标", Icon.Grid),
            FolderViewMode.List => ("列表", Icon.List),
            FolderViewMode.Details => ("详细信息", Icon.Table),
            FolderViewMode.Tiles => ("平铺", Icon.LayoutColumnTwo),
            FolderViewMode.Content => ("内容", Icon.ImageAltText),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        double size = mode switch {
            FolderViewMode.MediumIcons => 15,
            FolderViewMode.SmallIcons => 12,
            _ => 18
        };
        var tile = new StackPanel {
            Spacing = 3,
            Children = {
                new FluentIcon { Icon = symbol, FontSize = size, Width = 22, Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false },
                new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
        AutomationProperties.SetName(tile, label);
        return tile;
    }
}
