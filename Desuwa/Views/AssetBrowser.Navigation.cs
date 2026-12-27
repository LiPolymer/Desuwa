using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed partial class AssetBrowser {
    static readonly string[] SortNames = ["最近添加", "最近使用", "名称升序", "名称降序", "最早添加"];
    static readonly string[] Categories = ["全部素材", "已收藏", "最近使用", "素材缺失", "未使用", "当前壁纸"];
    static readonly Icon[] Symbols = [Icon.ImageMultiple, Icon.Star, Icon.Clock, Icon.Warning, Icon.DocumentDismiss, Icon.Desktop];
    readonly AssetPageViewModel? _manager;
    readonly AssetGroupTree _tree;
    readonly Dictionary<Guid, int> _counts = [];
    int _ungrouped;
    bool _hasMissing;
    int _sort;
    int _category;
    Guid? _group;
    bool _compact;
    bool _docked;
    double _sidebarWidth;
    BrowserView _view = null!;

    sealed record BrowserView(bool List, double Zoom, int Sort, int Category, Guid? Group, Guid[] Expanded,
        bool Docked, double Width, double Scroll, string? Kind);

    string ViewPath => Path.Combine(_library.BaseDirectory,
        _manager != null ? "browser.json" : _filter != null ? "browser-picker.json" :
        _picking ? "browser-members.json" : "browser-editor.json");

    BrowserView ReadView() {
        try {
            if (File.Exists(ViewPath) && JsonSerializer.Deserialize<BrowserView>(File.ReadAllBytes(ViewPath)) is { Expanded: not null } view)
                return view;
        } catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
            // Preferences are disposable; never prevent access to the catalog.
        }
        return new(false, _picking ? 128 : 144, _picking ? 1 : 0, 0, null, [], _manager != null, 180, 0, null);
    }

    void SaveView() {
        var view = new BrowserView(ListMode.IsChecked == true, Zoom.Value, _sort, _category, _group, _tree.Expanded.ToArray(),
            _docked, _compact || !_docked ? _sidebarWidth : Body.ColumnDefinitions[0].ActualWidth, Viewport.Offset.Y,
            Kind.SelectedIndex > 0 ? Kind.SelectedItem as string : null);
        var temp = ViewPath + $".{Guid.NewGuid():N}.tmp";
        try {
            Directory.CreateDirectory(_library.BaseDirectory);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(view));
            File.Move(temp, ViewPath, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    void RestoreScroll() {
        if (_view.Scroll <= 0)
            return;
        var y = _view.Scroll;
        _view = _view with { Scroll = 0 };
        Dispatcher.UIThread.Post(() => Viewport.Offset = new Vector(0, y), DispatcherPriority.Loaded);
    }

    void InitializeNavigation() {
        _view = ReadView();
        _tree.Expanded = _view.Expanded;
        _tree.Chosen += id => Browse(-1, id);
        ListMode.IsChecked = _view.List;
        Zoom.Value = Math.Clamp(_view.Zoom, Zoom.Minimum, Zoom.Maximum);
        _sort = Math.Clamp(_view.Sort, 0, SortNames.Length - 1);
        _sidebarWidth = Math.Clamp(_view.Width, 152, 320);
        _docked = _view.Docked;
        int count = _manager != null ? 5 : _picking ? 3 : 4;
        bool hasSceneBundle = _filter == null && _prefabs?.Bundle != null;
        _category = _view.Category >= -1 && (_view.Category < count || hasSceneBundle && _view.Category == 5) ? _view.Category : 0;
        _group = _category == -1 ? _view.Group : null;
        if (_manager != null)
            _manager.CurrentGroup = _group;
        void AddSmartButton(int index) {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            line.Children.Add(new FluentIcon { Icon = Symbols[index], FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = Categories[index], FontSize = 13 });
            var button = new ToggleButton { Content = line, Padding = new Thickness(10, 5), Tag = index,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                IsVisible = index != 3 };
            button.Classes.Add("navItem");
            AutomationProperties.SetName(button, Categories[index]);
            button.Click += (_, _) => Browse(index, null);
            Smart.Children.Add(button);
        }
        for (int i = 0; i < count; i++) {
            AddSmartButton(i);
            if (i == 0 && hasSceneBundle)
                AddSmartButton(5);
        }
        ToolTip.SetTip(SortButton, "排序：" + SortNames[_sort]);
        SortButton.Click += (_, _) => {
            var menu = new MenuFlyout();
            for (int i = 0; i < SortNames.Length; i++) {
                int index = i;
                var item = new MenuItem { Header = SortNames[i] };
                if (_sort == i)
                    item.Icon = new FluentIcon { Icon = Icon.Checkmark, FontSize = 14 };
                item.Click += (_, _) => {
                    _sort = index;
                    ToolTip.SetTip(SortButton, "排序：" + SortNames[_sort]);
                    Apply();
                };
                menu.Items.Add(item);
            }
            menu.ShowAt(SortButton);
        };
        Folders.Click += (_, _) => {
            if (!_compact)
                _docked = Folders.IsChecked == true;
            SetPane(Folders.IsChecked == true);
        };
        SizeChanged += (_, e) => {
            double width = e.NewSize.Width;
            Kind.IsVisible = _filter == null;
            Kind.Width = width < 365 ? 86 : 112;
            Search.PlaceholderText = width < 460 ? "搜索素材" : "搜索名称、标签或分组";
            bool compact = _picking || width < 500;
            if (compact != _compact || e.PreviousSize.Width == 0) {
                _compact = compact;
                SetPane(!compact && _docked);
            }
            if (!compact)
                Body.ColumnDefinitions[0].MaxWidth = Math.Clamp(width - 330, 152, 320);
        };
        AddHandler(KeyDownEvent, (_, e) => {
            if (e.Key == Key.Escape && _compact && Sidebar.IsVisible && e.Source is not TextBox) {
                SetPane(false);
                Folders.Focus();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    void SetPane(bool open) {
        var column = Body.ColumnDefinitions[0];
        if (Splitter.IsVisible && column.ActualWidth >= 152)
            _sidebarWidth = column.ActualWidth;
        Folders.IsChecked = Sidebar.IsVisible = open;
        Results.IsVisible = !_compact || !open;
        Splitter.IsVisible = open && !_compact;
        column.MinWidth = Splitter.IsVisible ? 152 : 0;
        column.Width = new GridLength(Splitter.IsVisible ? _sidebarWidth : 0);
        Body.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        Grid.SetColumnSpan(Sidebar, _compact ? 3 : 1);
    }

    void Browse(int category, Guid? group) {
        _category = category;
        _group = group;
        if (category == 2) {
            _sort = 1;
            ToolTip.SetTip(SortButton, "排序：" + SortNames[_sort]);
        }
        var returnToResults = _compact && Sidebar.IsVisible;
        if (returnToResults)
            SetPane(false);
        UpdateNavigation();
        Apply();
        if (returnToResults)
            Viewport.Focus();
    }

    void RefreshNavigation() {
        var byId = _library.Groups.ToDictionary(g => g.Id);
        if (_group is { } selected && !byId.ContainsKey(selected)) {
            _category = 0;
            _group = null;
        }
        _counts.Clear();
        _ungrouped = 0;
        _hasMissing = false;
        foreach (var tile in _catalog) {
            if (tile.Missing)
                _hasMissing = true;
            if (tile.IsSceneBundle || tile.IsPrefab)
                continue;
            if (tile.Entry.GroupId is not { } id) {
                _ungrouped++;
                continue;
            }
            while (true) {
                _counts[id] = _counts.GetValueOrDefault(id) + 1;
                if (!byId.TryGetValue(id, out var group) || group.ParentId is not { } parent)
                    break;
                id = parent;
            }
        }
        if (_category == 3 && !_hasMissing)
            _category = 0;
        UpdateNavigation();
    }

    void UpdateNavigation() {
        if (_manager != null)
            _manager.CurrentGroup = _group;
        for (int i = 0; i < Smart.Children.Count; i++) {
            var button = (ToggleButton)Smart.Children[i];
            int cat = button.Tag is int t ? t : i;
            if (cat == 3)
                button.IsVisible = _hasMissing;
            button.IsChecked = _category == cat;
        }
        _tree.Refresh(_counts, _ungrouped, _group, _category == -1);
        Crumbs.Children.Clear();
        void Add(string name, int category, Guid? id = null) {
            if (Crumbs.Children.Count > 0)
                Crumbs.Children.Add(new FluentIcon { Icon = Icon.ChevronRight, FontSize = 11, Opacity = .6, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = name, Background = Brushes.Transparent, BorderThickness = default,
                Padding = new Thickness(6, 2), FontSize = 13, MinHeight = 26 };
            button.Click += (_, _) => Browse(category, id);
            Crumbs.Children.Add(button);
        }
        Add(Categories[0], 0);
        if (_group != null) {
            var chain = new Stack<AssetGroup>();
            var id = _group;
            while (id != null && _library.Groups.FirstOrDefault(g => g.Id == id) is { } group) {
                chain.Push(group);
                id = group.ParentId;
            }
            foreach (var group in chain)
                Add(group.Name, -1, group.Id);
        } else if (_category != 0) {
            Add(_category < 0 ? "未分组" : Categories[_category], _category);
        }
        bool showHeader = !_picking || _category != 0 || _group != null;
        HeaderBar.IsVisible = showHeader;
        InlineCount.IsVisible = !showHeader;
        Dispatcher.UIThread.Post(() => PathScroll.Offset = new Vector(PathScroll.Extent.Width, 0), DispatcherPriority.Loaded);
    }
}
