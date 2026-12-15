using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Properties;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

public partial class EditorToolWindow : Window {
    const double ExpandedMinWidth = 560;
    const double ExpandedMinHeight = 260;
    const double CollapsedWidth = 360;
    const double CollapsedHeight = 48;

    bool _positioned;
    bool _collapsed;
    double _expandedWidth = 700;
    double _expandedHeight = 510;

    internal event Action? SaveRequested;
    internal event Action? FinishRequested;
    readonly HierarchyTree _tree = new();
    HierarchyCommands _commands = null!;
    CancellationTokenSource? _creation;

    public EditorToolWindow() => InitializeComponent();

    internal void ShowExpressions(SceneExpressions scope) {
        var flyout = new Flyout();
        flyout.Opening += (_, _) => flyout.Content = new SceneVariablesPanel(scope);
        VariablesButton.Flyout = flyout;
        VariablesButton.IsVisible = true;
    }

    internal void ShowDay(DayProgress day) {
        bool refreshing = false;
        void Refresh() {
            refreshing = true;
            var frame = day.Current;
            DaySlider.Value = frame.Minute;
            LiveTime.IsEnabled = day.Preview != null;
            DayLabel.Text = day.Preview == null ? $"本地 {frame}" : $"预览 {frame}";
            refreshing = false;
        }

        DaySlider.ValueChanged += (_, e) => {
            if (!refreshing)
                day.Preview = new PropertyFrame((int)Math.Round(e.NewValue));
        };
        var picker = new TimePickerPresenter { ClockIdentifier = "24HourClock" };
        var flyout = new Flyout { Content = picker };
        flyout.Opening += (_, _) => picker.Time = TimeSpan.FromMinutes(day.Current.Minute);
        picker.Confirmed += (_, _) => {
            day.Preview = new PropertyFrame((int)picker.Time.TotalMinutes);
            flyout.Hide();
        };
        picker.Dismissed += (_, _) => flyout.Hide();
        ChooseTime.Flyout = flyout;
        LiveTime.Click += (_, _) => day.Preview = null;
        day.Changed += Refresh;
        Closed += (_, _) => day.Changed -= Refresh;
        Refresh();
    }

    internal void Initialize(Window main, HierarchyCommands commands, int targetDisplayCount) {
        var theme = Bind(RequestedThemeVariantProperty, main.GetObservable(ActualThemeVariantProperty));
        Closed += (_, _) => theme.Dispose();
        Closing += OnWindowClosing;
        _commands = commands;
        TreeHost.Child = _tree;
        _tree.Initialize(commands.Root, commands.Registry, commands);
        Search.TextChanging += (_, _) => _tree.Filter(Search.Text ?? string.Empty);
        if (targetDisplayCount > 1) {
            SyncHint.Text = $"已同步 {targetDisplayCount} 台显示器";
            SyncHint.IsVisible = true;
        } else {
            SyncHint.IsVisible = false;
        }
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
    }

    void OnToggleCollapseClick(object? sender, RoutedEventArgs e) => SetCollapsed(!_collapsed);
    void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();
    void OnFinishClick(object? sender, RoutedEventArgs e) => FinishRequested?.Invoke();

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (!_collapsed && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    void OnWindowClosing(object? sender, WindowClosingEventArgs e) {
        if (e.CloseReason == WindowCloseReason.WindowClosing) {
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
    }

    internal void EndInput() {
        if (!IsVisible)
            return;
        _tree.EndInput();
        FocusManager.Focus(null);
    }

    internal void Shutdown() {
        if (_commands != null) {
            EndInput();
            AddButton.Flyout?.Hide();
            CancelCreation();
            _tree.Dispose();
        }
        Closing -= OnWindowClosing;
        Close();
    }

    void OnHierarchyKeyDown(object? sender, KeyEventArgs e) {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (FocusManager.GetFocusedElement() is TextBox input) {
            if (input == Search && e.Key == Key.Escape) {
                Search.Clear();
                FocusManager.Focus(null);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape) {
            if (_creation != null)
                CancelCreation();
            else
                _commands.Select(null, false);
            e.Handled = true;
        } else if (e.Key is Key.Delete or Key.F2 or Key.Insert) {
            ExecuteShortcut(e.Key);
            e.Handled = true;
        }
    }

    internal void ExecuteShortcut(Key key) {
        switch (key) {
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
        var name = string.IsNullOrWhiteSpace(parent.Name) ? _commands.Registry[parent.GetType()].Id : parent.Name;
        Destination.Text = $"添加到 {name}";
        Notice.IsVisible = false;
        if (CatalogList.Children.Count != 0)
            return;
        var entries = _commands.Registry.Registrations.Select(r => r.Catalog).OfType<ElementCatalogEntry>();
        foreach (var category in entries.GroupBy(entry => entry.Category)) {
            CatalogList.Children.Add(new TextBlock { Text = category.Key, FontSize = 12, Opacity = 0.7 });
            foreach (var entry in category) {
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                if (entry.IconFactory != null)
                    content.Children.Add(new Decorator { Width = 16, Height = 16, Child = entry.IconFactory() });
                content.Children.Add(new TextBlock { Text = entry.Name });
                var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch };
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
        } catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException) {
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
        AddButton.IsVisible = DeleteButton.IsVisible = !busy;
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
}
