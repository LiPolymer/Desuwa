using System;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Desuwa.Views;

internal sealed partial class AssetPickerPanel : UserControl {
    readonly Control _files;
    readonly Control _collections;
    int _selectedIndex;

    internal int SelectedIndex {
        get => _selectedIndex;
        set {
            var next = value == 1 ? 1 : 0;
            if (_selectedIndex == next &&
                FilesTab.IsChecked == (next == 0) &&
                CollectionsTab.IsChecked == (next == 1))
                return;
            _selectedIndex = next;
            ApplySelection();
            SelectionChanged?.Invoke(next);
        }
    }

    internal event Action<int>? SelectionChanged;

    internal AssetPickerPanel(Control files, Control collections, string collectionsLabel, int initialIndex = 0) {
        _files = files;
        _collections = collections;
        InitializeComponent();
        CollectionsLabel.Text = collectionsLabel;
        AutomationProperties.SetName(CollectionsTab, collectionsLabel);
        ContentHost.Children.Add(files);
        ContentHost.Children.Add(collections);
        _selectedIndex = initialIndex == 1 ? 1 : 0;
        ApplySelection();
        FilesTab.IsCheckedChanged += (_, _) => {
            if (FilesTab.IsChecked == true)
                SetIndex(0);
        };
        CollectionsTab.IsCheckedChanged += (_, _) => {
            if (CollectionsTab.IsChecked == true)
                SetIndex(1);
        };
    }

    void SetIndex(int index) {
        if (_selectedIndex == index)
            return;
        _selectedIndex = index;
        _files.IsVisible = index == 0;
        _collections.IsVisible = index == 1;
        SelectionChanged?.Invoke(index);
    }

    void ApplySelection() {
        FilesTab.IsChecked = _selectedIndex == 0;
        CollectionsTab.IsChecked = _selectedIndex == 1;
        _files.IsVisible = _selectedIndex == 0;
        _collections.IsVisible = _selectedIndex == 1;
    }
}
