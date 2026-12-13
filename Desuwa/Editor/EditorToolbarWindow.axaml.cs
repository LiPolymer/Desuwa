using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace Desuwa.Editor;

public partial class EditorToolbarWindow : Window {
    public EditorToolbarWindow() => InitializeComponent();

    internal event Action? SaveRequested;
    void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();

    internal event Action? ToolsToggled;

    internal bool ToolsVisible {
        get => ToolsToggle.IsChecked == true;
        set => ToolsToggle.IsChecked = value;
    }

    internal void ShowOn(Screen screen) {
        var area = screen.WorkingArea;
        int width = (int)Math.Round(Width * screen.Scaling);
        int inset = (int)Math.Round(24 * screen.Scaling);
        Position = new PixelPoint(area.X + Math.Max(0, area.Width - width) / 2, area.Y + inset);
        Show();
        Grip.Focus();
    }

    internal void SetSelection(int count) => Selection.Text = count == 0 ? "未选择" : $"已选择 {count} 项";

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnToolsClick(object? sender, RoutedEventArgs e) => ToolsToggled?.Invoke();

    void OnFinish(object? sender, RoutedEventArgs e) => Close();
}
