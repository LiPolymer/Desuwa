using System;
using Avalonia.Automation;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Views;

internal sealed partial class AssetPickerPanel : UserControl {
    readonly Control _files;
    readonly Control _collections;
    int _selectedIndex;

    internal int SelectedIndex {
        get => _selectedIndex;
        set {
            var next = value == 1 ? 1 : 0;
            var targetItem = next == 1 ? CollectionsTab : FilesTab;
            if (_selectedIndex == next && ReferenceEquals(ModeNav.SelectedItem, targetItem))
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
        CollectionsTab.Content = collectionsLabel;
        AutomationProperties.SetName(FilesTab, "文件");
        AutomationProperties.SetName(CollectionsTab, collectionsLabel);
        ContentHost.Children.Add(files);
        ContentHost.Children.Add(collections);
        _selectedIndex = initialIndex == 1 ? 1 : 0;
        ApplySelection();
        ModeNav.SelectionChanged += OnNavSelectionChanged;
    }

    void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e) {
        int next = ReferenceEquals(e.SelectedItem, CollectionsTab) ? 1 : 0;
        if (_selectedIndex == next)
            return;
        _selectedIndex = next;
        _files.IsVisible = next == 0;
        _collections.IsVisible = next == 1;
        SelectionChanged?.Invoke(next);
    }

    void ApplySelection() {
        ModeNav.SelectedItem = _selectedIndex == 1 ? CollectionsTab : FilesTab;
        _files.IsVisible = _selectedIndex == 0;
        _collections.IsVisible = _selectedIndex == 1;
    }
}
