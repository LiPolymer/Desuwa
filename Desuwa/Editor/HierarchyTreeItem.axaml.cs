using System;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Editor;

public partial class HierarchyTreeItem : TreeViewItem {
    readonly HierarchyTree _owner = null!;
    readonly PluginRegistration _entry = null!;
    bool? _expandedBeforeSearch;

    internal Element Model { get; } = null!;
    protected override Type StyleKeyOverride => typeof(TreeViewItem);

    public HierarchyTreeItem() => InitializeComponent();

    internal HierarchyTreeItem(HierarchyTree owner, Element model, PluginRegistration entry) : this() {
        _owner = owner;
        Model = model;
        _entry = entry;
        Icon.Child = entry.Catalog?.IconFactory?.Invoke() ?? new FluentIcon { Icon = FluentIcons.Common.Icon.Apps, FontSize = 16 };
        RefreshCaption();
        RefreshEnabled();
        RefreshLocked();
        model.PropertyChanged += OnModelChanged;
        if (model is IContainer container)
            container.Children.CollectionChanged += OnChildrenChanged;
    }

    internal void Detach() {
        Model.PropertyChanged -= OnModelChanged;
        if (Model is IContainer container)
            container.Children.CollectionChanged -= OnChildrenChanged;
    }

    void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => _owner.UpdateChildren(this, e);

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(Element.Name)) {
            RefreshCaption();
            _owner.RefreshFilter();
        } else if (e.PropertyName == nameof(Element.IsEnabled)) {
            RefreshEnabled();
        } else if (e.PropertyName == nameof(Element.IsLocked)) {
            RefreshLocked();
        }
    }

    void RefreshCaption() {
        string type = _entry.Catalog?.Name ?? _entry.Id;
        Caption.Text = string.IsNullOrWhiteSpace(Model.Name) ? type : Model.Name;
        AutomationProperties.SetName(this, Caption.Text);
        ToolTip.SetTip(Display, Caption.Text == type ? type : $"{Caption.Text} · {type}");
        RefreshToggleAccessibility();
    }

    void RefreshEnabled() {
        // The row stays interactive even when the scene element is disabled.
        Caption.Opacity = Icon.Opacity = Model.IsEnabled ? 1 : 0.55;
        ToggleEnabledIcon.Icon = Model.IsEnabled ? FluentIcons.Common.Icon.Eye : FluentIcons.Common.Icon.EyeOff;
        ToggleEnabledButton.Classes.Set("off", !Model.IsEnabled);
        ToolTip.SetTip(ToggleEnabledButton, Model.IsEnabled ? "停用" : "启用");
        RefreshToggleAccessibility();
    }

    void RefreshToggleAccessibility() {
        if (Model == null)
            return;
        var action = Model.IsEnabled ? "停用" : "启用";
        AutomationProperties.SetName(ToggleEnabledButton, $"{action} {Caption.Text}");
    }

    void OnToggleEnabledClick(object? sender, RoutedEventArgs e) {
        if (Model != null)
            Model.IsEnabled = !Model.IsEnabled;
        e.Handled = true;
    }

    void RefreshLocked() => LockIcon.IsVisible = Model.IsLocked;

    internal bool ApplyFilter(string query) {
        bool childMatch = false;
        foreach (var child in Items)
            childMatch |= ((HierarchyTreeItem)child!).ApplyFilter(query);

        if (query.Length == 0) {
            if (_expandedBeforeSearch is { } expanded)
                IsExpanded = expanded;
            _expandedBeforeSearch = null;
            IsVisible = true;
        } else {
            _expandedBeforeSearch ??= IsExpanded;
            if (childMatch)
                IsExpanded = true;
            IsVisible = childMatch || Model.Parent == null || Model.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || _entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || _entry.Catalog?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        }
        return IsVisible;
    }

    // Double-click edits the name; the chevron still expands the branch.
    protected override void OnHeaderDoubleTapped(TappedEventArgs e) => e.Handled = true;

    internal void Edit(TextBox editor) {
        Display.IsVisible = false;
        Row.Children.Add(editor);
    }

    internal void EndEdit(TextBox editor) {
        Row.Children.Remove(editor);
        Display.IsVisible = true;
    }

    internal double HeaderFraction(PointerEventArgs e) => e.GetPosition(Row).Y / Row.Bounds.Height;
    internal void MarkDrop(Thickness thickness) => DropMark.BorderThickness = thickness;
}
