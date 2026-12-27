using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using CoupPixelRect = Desuwa.Coup.PixelRect;

namespace Desuwa.Views;

public partial class DisplayIdentifierWindow : Window {
    public DisplayIdentifierWindow() {
        InitializeComponent();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } main }) {
            var theme = this.Bind(RequestedThemeVariantProperty, main.GetObservable(ActualThemeVariantProperty));
            Closed += (_, _) => theme.Dispose();
        }
        PointerPressed += (_, _) => Close();
    }

    internal void ShowOn(Screen screen) {
        var area = screen.WorkingArea;
        ShowOn(new CoupPixelRect(area.X, area.Y, area.Right, area.Bottom), screen.Scaling);
    }

    internal void ShowOn(CoupPixelRect workArea, double scale) {
        int inset = (int)Math.Round(24 * scale);
        int height = (int)Math.Round(Height * scale);
        Position = new PixelPoint(workArea.Left + inset, workArea.Bottom - height - inset);
        Show();
    }
}
