using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using Desuwa.Views;

namespace Desuwa.Editor;

public partial class EditorAssetsWindow : Window {
    AssetPreviewWindow? _preview;
    internal EditorWorkspace? Workspace { get; init; }

    public EditorAssetsWindow() => InitializeComponent();

    internal void ShowFor(AssetLibrary library, Window owner, ScopedAssetServices? scoped = null, Action<Guid>? editPrefab = null) {
        var assetBrowser = new AssetBrowser(library, prefabs: scoped, editPrefab: editPrefab);
        assetBrowser.Invoked += entry => Preview(library, assetBrowser, entry);
        BrowserHost.Child = assetBrowser;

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
        if (entry.KindId == DesuwaFrameworkPlugin.PrefabElementTypeId)
            return;
        if (_preview == null) {
            var preview = new AssetPreviewWindow();
            _preview = preview;
            preview.Closed += (_, _) => {
                if (_preview == preview)
                    _preview = null;
            };
        }
        var ownerLibrary = browser.ResolveOwnerLibrary(entry) ?? library;
        var items = browser.VisibleEntries
            .Where(e => e.KindId != DesuwaFrameworkPlugin.PrefabElementTypeId &&
                        ReferenceEquals(browser.ResolveOwnerLibrary(e) ?? library, ownerLibrary))
            .ToArray();
        _preview.ShowFor(this, ownerLibrary, entry, items);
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
