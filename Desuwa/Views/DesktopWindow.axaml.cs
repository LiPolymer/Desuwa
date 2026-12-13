using System;
using Avalonia.Controls;
using Desuwa.Framework.Runtime;

namespace Desuwa.Views;

public partial class DesktopWindow : Window {
    public DesktopWindow() => InitializeComponent();

    protected override void OnClosed(EventArgs e) {
        (Content as SceneSurface)?.Dispose();
        base.OnClosed(e);
    }

    protected override void OnOpened(EventArgs e) {
        base.OnOpened(e);
        // Never cover the desktop with an opaque fallback surface.
        if (ActualTransparencyLevel != WindowTransparencyLevel.Transparent)
            Close();
    }
}
