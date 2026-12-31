using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Prefabs;
using Desuwa.Ponder;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

public partial class EditorToolWindow : FloatingToolWindow, IInspectorHost {
    Window IInspectorHost.HostWindow => this;
    FANavigationView IInspectorHost.InspectorNav => InspectorNav;
    FANavigationViewItem IInspectorHost.PlacementTab => PlacementTab;
    FANavigationViewItemSeparator IInspectorHost.PlacementSeparator => PlacementSeparator;
    FANavigationViewItem IInspectorHost.ComponentTab => ComponentTab;
    FANavigationViewItem IInspectorHost.LayoutTab => LayoutTab;
    FANavigationViewItem IInspectorHost.ModifiersTab => ModifiersTab;
    FANavigationViewItem IInspectorHost.DeveloperTab => DeveloperTab;
    Border IInspectorHost.InspectorHeaderHost => InspectorHeaderHost;
    ScrollViewer IInspectorHost.SectionScroll => SectionScroll;
    Grid IInspectorHost.Sections => Sections;
    void IInspectorHost.SetInspectorCount(int count) => SetInspectorCount(count);
    void IInspectorHost.EndInput() => EndInput();
    void IInspectorHost.OpenPonder(PonderDefinition definition, PluginRegistry registry, IServiceProvider services) =>
        OpenPonder(definition, registry, services);
    double ExpandedMinWidth => ModifierPanel.IsVisible ? 370 : 560;
    double ExpandedMinHeight => ModifierPanel.IsVisible ? 350 : 260;
    const double CollapsedWidth = 360;
    const double CollapsedHeight = 48;

    bool _positioned;
    bool _collapsed;
    double _expandedWidth = 700;
    double _expandedHeight = 510;

    internal event Action? SaveRequested;
    internal event Action? FinishRequested;
    internal event Action? ExitPickingRequested;
    internal void SetPicking(bool active) => PickingBanner.IsVisible = active;
    void OnExitPickingClick(object? sender, RoutedEventArgs e) => ExitPickingRequested?.Invoke();
    readonly HierarchyTree _tree = new();
    internal bool HierarchyBusy => _tree.Busy || _creation != null || PickingBanner.IsVisible;
    internal void RevealElement(Desuwa.Framework.Elements.Element element) => _tree.RevealElement(element);
    readonly List<(Window Child, Window Owner)> _hiddenChildren = [];
    readonly PonderHost _ponderHost;
    HierarchyCommands _commands = null!;
    CancellationTokenSource? _creation;

    internal bool IsInspectorFocused =>
        FocusManager?.GetFocusedElement() is Visual visual &&
        (InspectorNav.IsVisualAncestorOf(visual) || visual == InspectorNav ||
         InspectorHeaderHost.IsVisualAncestorOf(visual) || visual == InspectorHeaderHost);

    internal void SetSaveStatusOverride(string text) {
        SaveStatusText.ClearValue(TextBlock.TextProperty);
        CollapsedSaveStatusText.ClearValue(TextBlock.TextProperty);
        SaveStatusText.Text = text;
        CollapsedSaveStatusText.Text = text;
    }

    public EditorToolWindow() {
        InitializeComponent();
        _ponderHost = new PonderHost(this);
        Closed += (_, _) => _ponderHost.Dispose();
    }

    internal void OpenPonder(PonderDefinition definition, PluginRegistry registry, IServiceProvider services) =>
        _ponderHost.Open(definition, registry, services);

    internal void Initialize(Window main, HierarchyCommands commands, int targetDisplayCount,
        string? prefabBreadcrumb = null, Action<bool>? onDimBackgroundChanged = null) {
        _ponderHost.Gallery = (main.DataContext as ViewModels.MainViewModel)?.Gallery;
        if (!string.IsNullOrWhiteSpace(prefabBreadcrumb)) {
            PrefabBreadcrumb.Text = prefabBreadcrumb;
            SceneGrip.IsVisible = false;
            PrefabBanner.IsVisible = true;
            FinishButton.IsVisible = false;
            CollapsedFinishButton.Content = "保存并返回";
            ToolTip.SetTip(SaveButton, "保存预置 (Ctrl+S)");
            ToolTip.SetTip(CollapsedSaveButton, "保存预置 (Ctrl+S)");
            AutomationProperties.SetName(SaveButton, "保存预置");
            AutomationProperties.SetName(CollapsedSaveButton, "保存预置");
            if (onDimBackgroundChanged != null) {
                DimBackgroundToggle.IsVisible = true;
                DimBackgroundToggle.IsChecked = false;
                DimBackgroundToggle.IsCheckedChanged += (_, _) =>
                    onDimBackgroundChanged(DimBackgroundToggle.IsChecked == true);
            } else {
                DimBackgroundToggle.IsVisible = false;
            }
        } else {
            PrefabBanner.IsVisible = false;
            DimBackgroundToggle.IsVisible = false;
            FinishButton.IsVisible = true;
            CollapsedFinishButton.Content = "完成";
        }
        var theme = Bind(RequestedThemeVariantProperty, main.GetObservable(ActualThemeVariantProperty));
        Closed += (_, _) => theme.Dispose();
        Closing += OnWindowClosing;
        _commands = commands;
        TreeHost.Child = _tree;
        _tree.Initialize(commands.Root, commands.Registry, commands, CanDuplicateSelection, DuplicateSelection);
        _tree.SearchChanged += UpdateSearchStatus;
        Search.TextChanging += (_, _) => {
            ClearSearch.IsVisible = !string.IsNullOrEmpty(Search.Text);
            _tree.Filter(Search.Text ?? string.Empty);
        };
        Search.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Bubble);
        if (targetDisplayCount > 1) {
            SyncHint.Text = $"已同步 {targetDisplayCount} 台显示器";
            SyncHint.IsVisible = true;
        } else {
            SyncHint.IsVisible = false;
        }
    }

    internal void UseModifierLayout() {
        ModifierPanel.IsVisible = CancelPrefab.IsVisible = true;
        HierarchyPanel.IsVisible = InspectorSplitter.IsVisible = AssetsButton.IsVisible = PropertyTitle.IsVisible = false;
        for (int i = 0; i < 2; i++) {
            ExpandedRoot.ColumnDefinitions[i].MinWidth = 0;
            ExpandedRoot.ColumnDefinitions[i].Width = new GridLength(0);
        }
        Grid.SetColumn(SectionHeader, 2);
        SectionHeader.HorizontalAlignment = HorizontalAlignment.Left;
        SectionHeader.ColumnDefinitions[1].Width = GridLength.Auto;
        SectionHeader.ColumnSpacing = 8;
        HierarchyTitle.Text = "属性";
        PropertyHeader.HorizontalAlignment = HorizontalAlignment.Right;
        MinWidth = ExpandedMinWidth;
        MinHeight = ExpandedMinHeight;
        Width = 440;
        Height = 560;
    }

    internal void ShowOn(Screen screen) {
        if (!_positioned) {
            var area = screen.WorkingArea;
            double scale = screen.Scaling;
            const int inset = 24;
            MinWidth = ExpandedMinWidth;
            MinHeight = ExpandedMinHeight;
            _expandedWidth = Math.Clamp(area.Width / scale - 2 * inset, ExpandedMinWidth, Width);
            _expandedHeight = Math.Clamp(area.Height / scale - 2 * inset, ExpandedMinHeight, Height);
            Width = _expandedWidth;
            Height = _expandedHeight;
            Position = new PixelPoint(
                Math.Max(area.X, area.Right - (int)Math.Round((Width + inset) * scale)),
                area.Y + Math.Max(0, (area.Height - (int)Math.Round(Height * scale)) / 2));
            _positioned = true;
        }
        Show();
        SyncSelection();
    }

    internal void EnsureExpanded() {
        if (_collapsed)
            SetCollapsed(false);
    }

    internal void FocusSearch() {
        EnsureExpanded();
        Activate();
        Search.Focus();
        Search.SelectAll();
    }

    void UpdateSearchStatus() {
        SearchStatus.IsVisible = _tree.IsSearching;
        var count = _tree.MatchCount;
        var active = _tree.MatchNumber;
        SearchStatus.Text = count == 0 ? "没有匹配的组件" : active == 0 ? $"{count} 个结果" : $"第 {active} 项，共 {count} 项";
    }

    void OnSearchKeyDown(object? sender, KeyEventArgs e) {
        if (e.Source != Search)
            return;
        if (e.Key == Key.Enter && _tree.IsSearching && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) {
            _tree.StepSearch(e.KeyModifiers == KeyModifiers.Shift);
        } else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down) {
            _tree.FocusSearchResult(e.Key == Key.Up);
        } else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape) {
            Search.Clear();
            _tree.FocusSelection();
        } else {
            return;
        }
        e.Handled = true;
    }

    void OnClearSearchClick(object? sender, RoutedEventArgs e) {
        Search.Clear();
        Search.Focus();
    }

    void SetCollapsed(bool collapsed) {
        if (_collapsed == collapsed)
            return;

        double oldWidth = Width;
        if (collapsed) {
            _expandedWidth = Math.Max(ExpandedMinWidth, Width);
            _expandedHeight = Math.Max(ExpandedMinHeight, Height);
            EndInput();
            AddButton.Flyout?.Hide();
            CancelCreation();
            HideOwnedWindows();

            _collapsed = true;
            ExpandedRoot.IsVisible = false;
            CollapsedBar.IsVisible = true;
            CanResize = false;
            MinWidth = CollapsedWidth;
            MinHeight = CollapsedHeight;
            Width = CollapsedWidth;
            Height = CollapsedHeight;
        } else {
            _collapsed = false;
            CollapsedBar.IsVisible = false;
            ExpandedRoot.IsVisible = true;
            MinWidth = ExpandedMinWidth;
            MinHeight = ExpandedMinHeight;
            Width = _expandedWidth;
            Height = _expandedHeight;
            CanResize = true;
        }

        // Keep the top-right collapse/expand button anchored under the pointer.
        double scale = RenderScaling > 0 ? RenderScaling : 1;
        int dx = (int)Math.Round((oldWidth - Width) * scale);
        int nextX = Position.X + dx;
        int nextY = Position.Y;
        if (Screens.ScreenFromWindow(this) is { } screen) {
            var area = screen.WorkingArea;
            int wPx = (int)Math.Round(Width * scale);
            int hPx = (int)Math.Round(Height * scale);
            nextX = Math.Clamp(nextX, area.X, Math.Max(area.X, area.Right - wPx));
            nextY = Math.Clamp(nextY, area.Y, Math.Max(area.Y, area.Bottom - hPx));
        }
        Position = new PixelPoint(nextX, nextY);
        if (!collapsed)
            RestoreOwnedWindows();
    }

    void HideOwnedWindows() {
        ClearHiddenChildren();
        void Collect(Window parent) {
            foreach (var child in parent.OwnedWindows.ToArray()) {
                if (!child.IsVisible)
                    continue;
                _hiddenChildren.Add((child, parent));
                child.Closed += OnHiddenChildClosed;
                Collect(child);
            }
        }
        Collect(this);
        for (int i = _hiddenChildren.Count - 1; i >= 0; i--)
            _hiddenChildren[i].Child.Hide();
    }

    void RestoreOwnedWindows() {
        var toRestore = _hiddenChildren.ToArray();
        ClearHiddenChildren();
        foreach (var (child, owner) in toRestore) {
            if (!child.IsVisible)
                child.Show(owner);
        }
        if (toRestore.Length > 0)
            Activate();
    }

    void OnHiddenChildClosed(object? sender, EventArgs e) {
        if (sender is Window child) {
            child.Closed -= OnHiddenChildClosed;
            _hiddenChildren.RemoveAll(entry => entry.Child == child);
        }
    }

    void ClearHiddenChildren() {
        foreach (var (child, _) in _hiddenChildren)
            child.Closed -= OnHiddenChildClosed;
        _hiddenChildren.Clear();
    }

    void OnToggleCollapseClick(object? sender, RoutedEventArgs e) => SetCollapsed(!_collapsed);
    void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();
    void OnFinishClick(object? sender, RoutedEventArgs e) => FinishRequested?.Invoke();

    void OnWindowClosing(object? sender, WindowClosingEventArgs e) {
        if (e.CloseReason == WindowCloseReason.WindowClosing && !ModifierPanel.IsVisible) {
            e.Cancel = true;
            FinishRequested?.Invoke();
        }
    }

    internal void SetInspectorCount(int count) {
        SectionScroll.Offset = default;
        EmptyHint.IsVisible = count == 0;
        InspectorNav.IsVisible = count != 0;
    }

    internal void SyncSelection() {
        _tree.SyncSelection(_commands.Selection);
        AddButton.IsEnabled = _commands.AddTarget != null;
        if (!AddButton.IsEnabled)
            AddButton.Flyout!.Hide();
        DeleteButton.IsEnabled = _commands.CanDelete;
        DuplicateButton.IsEnabled = _commands.CanDuplicate;
    }

    internal void EndInput() {
        if (!IsVisible)
            return;
        _tree.EndInput();
        FocusManager.Focus(null);
    }

    internal bool PrefabSaved { get; private set; }

    internal void ReturnFromPrefab(bool saved) {
        PrefabSaved = saved;
        Close();
    }

    internal void Shutdown() {
        ClearHiddenChildren();
        if (_commands != null) {
            EndInput();
            AddButton.Flyout?.Hide();
            CancelCreation();
            _tree.Dispose();
        }
        Closing -= OnWindowClosing;
        if (TryGetPlatformHandle() != null) Close();
    }

    void OnHierarchyKeyDown(object? sender, KeyEventArgs e) {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (FocusManager.GetFocusedElement() is TextBox)
            return;
        if (e.Key == Key.Escape) {
            if (_creation != null)
                CancelCreation();
            else if (_tree.IsSearching) {
                Search.Clear();
                _tree.FocusSelection();
            } else
                _commands.Select(null, false);
            e.Handled = true;
        } else if (e.Key is Key.Delete or Key.F2 or Key.Insert) {
            ExecuteShortcut(e.Key);
            e.Handled = true;
        }
    }

    internal void ExecuteShortcut(Key key) {
        switch (key) {
            case Key.D:
                DuplicateSelection();
                break;
            case Key.Delete:
                _commands.Delete();
                break;
            case Key.F2 when _commands.CanRename:
                EnsureExpanded();
                Activate();
                Search.Clear();
                _tree.BeginRename();
                break;
            case Key.Insert:
                OpenCatalog();
                break;
        }
    }

    internal void OpenCatalog() {
        if (_creation == null && _commands.AddTarget != null) {
            EnsureExpanded();
            Activate();
            AddButton.Flyout!.ShowAt(AddButton);
        }
    }

    void OnCatalogOpening(object? sender, EventArgs e) {
        if (_commands.AddTarget is not Element parent)
            return;
        var destination = string.IsNullOrWhiteSpace(parent.Name)
            ? InspectorHeader.DisplayName(parent, _commands.Registry) : parent.Name;
        Destination.Text = $"添加到 {destination}";
        Notice.IsVisible = false;
        if (CatalogList.Children.Count != 0)
            return;
        var entries = _commands.Registry.ElementCatalog;
        foreach (var category in entries.GroupBy(entry => entry.Category)) {
            CatalogList.Children.Add(new TextBlock { Text = category.Key, FontSize = 12, Opacity = 0.7 });
            foreach (var entry in category) {
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                if (entry.IconFactory != null)
                    content.Children.Add(new Decorator { Width = 16, Height = 16, Child = entry.IconFactory() });
                var name = new TextBlock { Text = entry.Name };
                content.Children.Add(entry.PrefabId != null ? PrefabMark.After(name) : name);
                var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch };
                if (entry.Description is { } description) ToolTip.SetTip(button, description);
                button.Click += (_, _) => CreateElement(entry);
                CatalogList.Children.Add(button);
            }
        }
        if (CatalogList.Children.Count == 0)
            CatalogList.Children.Add(new TextBlock { Text = "当前没有可添加的组件。" });
    }

    async void CreateElement(ElementCatalogEntry entry) {
        AddButton.Flyout!.Hide();
        if (_creation != null)
            return;
        using var source = new CancellationTokenSource();
        _creation = source;
        SetBusy(true);
        try {
            if (await _commands.CreateAsync(entry, this, source.Token)) {
                Search.Clear();
                SyncSelection();
            }
        } catch (OperationCanceledException) {
            // File pickers and plugin configuration dialogs can cancel independently.
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
                                     UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            if (!source.IsCancellationRequested) {
                Notice.Text = $"无法添加{entry.Name}：{ex.Message}";
                Notice.IsVisible = true;
            }
        } finally {
            if (_creation == source) {
                _creation = null;
                SetBusy(false);
            }
        }
    }

    void SetBusy(bool busy) {
        AddButton.IsVisible = DeleteButton.IsVisible = DuplicateButton.IsVisible = !busy;
        CancelButton.IsVisible = busy;
    }

    internal bool TryCancelCreation() {
        if (_creation == null)
            return false;
        CancelCreation();
        return true;
    }

    void CancelCreation() {
        if (_creation is not { } source)
            return;
        _creation = null;
        SetBusy(false);
        source.Cancel();
    }

    void OnCancel(object? sender, RoutedEventArgs e) => CancelCreation();
    void OnDelete(object? sender, RoutedEventArgs e) => _commands.Delete();
    void OnDuplicate(object? sender, RoutedEventArgs e) => DuplicateSelection();

    bool CanDuplicateSelection() => _creation == null && _commands.CanDuplicate;

    void DuplicateSelection() {
        if (!CanDuplicateSelection())
            return;
        EndInput();
        try {
            _commands.Duplicate();
            Notice.IsVisible = false;
        } catch (JsonException ex) {
            Notice.Text = $"无法创建副本：{ex.Message}";
            Notice.IsVisible = true;
        }
    }
}
