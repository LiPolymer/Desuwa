using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;

namespace Desuwa.Views;

public partial class DisplayIdentifierWindow : Window {
    public DisplayIdentifierWindow() {
        InitializeComponent();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } main }) {
            var theme = this.Bind(RequestedThemeVariantProperty, main.GetObservable(ActualThemeVariantProperty));
            Closed += (_, _) => theme.Dispose();
        }
    }

    internal void ShowOn(Screen screen) {
        var area = screen.WorkingArea;
        int inset = (int)Math.Round(24 * screen.Scaling);
        int height = (int)Math.Round(Height * screen.Scaling);
        Position = new PixelPoint(area.X + inset, area.Bottom - height - inset);
        Show();
    }
}
