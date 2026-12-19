using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;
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

        this.ShowBeside(owner);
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
