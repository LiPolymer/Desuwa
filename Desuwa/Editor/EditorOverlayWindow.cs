using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Coup;

namespace Desuwa.Editor;

internal sealed class EditorOverlayWindow : Window {
    // Fully transparent pixels can pass through native hit testing on Windows.
    internal Canvas Canvas { get; } = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };

    internal EditorOverlayWindow(MonitorInfo monitor) {
        Title = $"Desuwa · 编辑 · {monitor.DeviceName}";
        WindowDecorations = WindowDecorations.None;
        CanResize = CanMinimize = CanMaximize = false;
        ShowInTaskbar = ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = TransparencyBackgroundFallback = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = new Grid { Children = { Canvas } };
        var bounds = monitor.MonitorBounds;
        Position = new Avalonia.PixelPoint(bounds.Left, bounds.Top);
        Width = bounds.Width / monitor.DpiScale;
        Height = bounds.Height / monitor.DpiScale;
        Win32Properties.AddWndProcHookCallback(this, OnMessage);
    }

    // Keep keyboard focus on the tool window instead of activating Explorer on every click.
    static nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled) {
        const uint WM_MOUSEACTIVATE = 0x0021;
        const int MA_NOACTIVATE = 3;
        if (message != WM_MOUSEACTIVATE)
            return 0;
        handled = true;
        return MA_NOACTIVATE;
    }

    protected override void OnClosed(EventArgs e) {
        Win32Properties.RemoveWndProcHookCallback(this, OnMessage);
        base.OnClosed(e);
    }
}
