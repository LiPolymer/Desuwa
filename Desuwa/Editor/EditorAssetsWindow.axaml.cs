using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

public partial class EditorAssetsWindow : Window {
    public EditorAssetsWindow() => InitializeComponent();

    internal void ShowFor(AssetLibrary library, Window owner) {
        BrowserHost.Child = new AssetBrowser(library);
        Dismiss.Click += (_, _) => Close();
        KeyDown += (_, e) => {
            if (!e.Handled && e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };

        var theme = Bind(RequestedThemeVariantProperty, owner.GetObservable(ActualThemeVariantProperty));
        Closed += (_, _) => theme.Dispose();
        Topmost = owner.Topmost;
        PositionBeside(owner);
        Show(owner);
    }

    void PositionBeside(Window owner) {
        if (owner.Screens.ScreenFromWindow(owner) is { } screen) {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, area.Width / scale));
            Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, area.Height / scale));
            int width = (int)Math.Round(Width * scale);
            int height = (int)Math.Round(Height * scale);
            int gap = (int)Math.Round(8 * scale);
            int x = owner.Position.X - width - gap;
            if (x < area.X) x = owner.PointToScreen(new Point(owner.Bounds.Width, 0)).X + gap;
            Position = new PixelPoint(
                Math.Clamp(x, area.X, Math.Max(area.X, area.Right - width)),
                Math.Clamp(owner.Position.Y, area.Y, Math.Max(area.Y, area.Bottom - height)));
        } else {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }
}
