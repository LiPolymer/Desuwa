using System;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

public partial class EditorAssetsWindow : Window {
    AssetPreviewWindow? _preview;
    PrefabBrowserPanel? _prefabBrowser;

    public EditorAssetsWindow() => InitializeComponent();

    internal void ShowFor(AssetLibrary library, Window owner, ScopedAssetServices? scoped = null, Action<Guid>? editPrefab = null) {
        var assetBrowser = new AssetBrowser(library);
        assetBrowser.Invoked += entry => Preview(library, assetBrowser, entry);
        BrowserHost.Child = assetBrowser;

        if (scoped != null) {
            ModeBar.IsVisible = true;
            _prefabBrowser = new PrefabBrowserPanel(scoped, editPrefab, this);
            bool switching = false;
            AssetsTab.IsCheckedChanged += (_, _) => {
                if (switching) return;
                switching = true;
                AssetsTab.IsChecked = true;
                PrefabsTab.IsChecked = false;
                BrowserHost.Child = assetBrowser;
                switching = false;
            };
            PrefabsTab.IsCheckedChanged += (_, _) => {
                if (switching) return;
                switching = true;
                PrefabsTab.IsChecked = true;
                AssetsTab.IsChecked = false;
                BrowserHost.Child = _prefabBrowser;
                switching = false;
            };
        }

        Dismiss.Click += (_, _) => Close();
        Closed += (_, _) => {
            _preview?.Close();
            _prefabBrowser?.Dispose();
        };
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
