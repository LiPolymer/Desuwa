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
using Desuwa.Framework.Plugins;

namespace Desuwa.Editor;

public partial class EditorToolWindow : Window {
    bool _positioned;
    internal event Action? HideRequested;
    readonly HierarchyTree _tree = new();
    HierarchyCommands _commands = null!;
    CancellationTokenSource? _creation;

    public EditorToolWindow() => InitializeComponent();

    internal void Initialize(Window main, HierarchyCommands commands) {
        var theme = Bind(RequestedThemeVariantProperty, main.GetObservable(ActualThemeVariantProperty));
        Closed += (_, _) => theme.Dispose();
        Closing += OnWindowClosing;
        _commands = commands;
        TreeHost.Child = _tree;
        _tree.Initialize(commands.Root, commands.Registry, commands);
        Search.TextChanging += (_, _) => _tree.Filter(Search.Text ?? string.Empty);
    }

    internal void ShowOn(Screen screen) {
        if (!_positioned) {
            var area = screen.WorkingArea;
            double scale = screen.Scaling;
            const int inset = 24;
            MinWidth = 520;
            MinHeight = 260;
            Width = Math.Clamp(area.Width / scale - 2 * inset, MinWidth, Width);
            Height = Math.Clamp(area.Height / scale - 2 * inset, MinHeight, Height);
            Position = new PixelPoint(
                Math.Max(area.X, area.Right - (int)Math.Round((Width + inset) * scale)),
                area.Y + Math.Max(0, (area.Height - (int)Math.Round(Height * scale)) / 2));
            _positioned = true;
        }
        Show();
        SyncSelection();
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    void OnWindowClosing(object? sender, WindowClosingEventArgs e) {
        if (e.CloseReason == WindowCloseReason.WindowClosing) {
            e.Cancel = true;
            HideRequested?.Invoke();
        }
    }

    internal void SetInspectorCount(int count) {
        SectionScroll.Offset = default;
        EmptyHint.IsVisible = count == 0;
        SectionScroll.IsVisible = count != 0;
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

    internal void HidePanel() {
        EndInput();
        AddButton.Flyout!.Hide();
        CancelCreation();
        Hide();
    }

    internal void Shutdown() {
        if (_commands != null) {
            HidePanel();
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
