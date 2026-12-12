using System;
using Avalonia.Controls;

namespace Desuwa.Views;

public partial class DesktopWindow : Window {
    public DesktopWindow() => InitializeComponent();

    protected override void OnOpened(EventArgs e) {
        base.OnOpened(e);
        // Never cover the desktop with an opaque fallback surface.
        if (ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
            Close();
    }
}
