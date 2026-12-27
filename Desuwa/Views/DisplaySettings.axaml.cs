using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class DisplaySettings : UserControl {
    readonly DisplayTopologyView _topology = new() {
        SelectionMode = DisplayTopologySelectionMode.Single
    };
    DisplaySettingsViewModel? _vm;
    bool _syncingSelection;

    public DisplaySettings() {
        InitializeComponent();
        TopologyHost.Child = _topology;
        _topology.SelectionChanged += OnTopologySelectionChanged;
        DataContextChanged += (_, _) => Bind(DataContext as DisplaySettingsViewModel);
        Unloaded += (_, _) => Bind(null);
        Loaded += (_, _) => Bind(DataContext as DisplaySettingsViewModel);
    }

    void Bind(DisplaySettingsViewModel? next) {
        if (ReferenceEquals(_vm, next))
            return;
        if (_vm != null) {
            _vm.TopologyChanged -= SyncTopology;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _vm = next;
        _topology.Covers = next?.Covers;
        if (_vm != null) {
            _vm.TopologyChanged += SyncTopology;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            SyncTopology();
        } else {
            _topology.SetItems([], []);
        }
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName != nameof(DisplaySettingsViewModel.SelectedDisplay) || _vm == null || _syncingSelection)
            return;
        var id = _vm.SelectedDisplay?.PersistentId;
        _topology.SetSelectedIds(id != null ? [id] : []);
    }

    void OnTopologySelectionChanged() {
        if (_vm == null || _syncingSelection)
            return;
        var selectedId = _topology.SelectedIds.FirstOrDefault();
        if (selectedId == null)
            return;
        _syncingSelection = true;
        try {
            _vm.SelectDisplay(selectedId);
        } finally {
            _syncingSelection = false;
        }
    }

    void SyncTopology() {
        if (_vm == null)
            return;
        var items = _vm.BuildTopologyItems();
        TopologyHost.IsVisible = items.Count > 0;
        var selectedId = _vm.SelectedDisplay?.PersistentId;
        _topology.SetItems(items, selectedId != null ? [selectedId] : []);
    }
}
