using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

public partial class EditorAssetsWindow : Window {
    AssetPreviewWindow? _preview;

    public EditorAssetsWindow() => InitializeComponent();

    internal void ShowFor(AssetLibrary library, Window owner) {
        var browser = new AssetBrowser(library);
        browser.Invoked += entry => Preview(library, browser, entry);
        BrowserHost.Child = browser;
        Dismiss.Click += (_, _) => Close();
        Closed += (_, _) => _preview?.Close();
        KeyDown += (_, e) => {
            if (!e.Handled && e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };

        this.ShowBeside(owner);
    }

    void Preview(AssetLibrary library, AssetBrowser browser, AssetEntry entry) {
        if (_preview == null) {
            var preview = new AssetPreviewWindow();
            _preview = preview;
            preview.Closed += (_, _) => {
                if (_preview == preview)
                    _preview = null;
            };
        }
        _preview.ShowFor(this, library, entry, browser.VisibleEntries);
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
