using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using FluentIcons.Avalonia.Fluent;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Editor;

public partial class HierarchyTreeItem : TreeViewItem {
    readonly HierarchyTree _owner = null!;
    readonly PluginRegistry _registry = null!;
    readonly double _indent;
    bool? _expandedBeforeSearch;
    string _path = string.Empty;
    bool _enabled, _locked;

    internal Element Model { get; } = null!;
    internal HierarchyTreeItem? ParentRow { get; }
    protected override Type StyleKeyOverride => typeof(TreeViewItem);

    public HierarchyTreeItem() => InitializeComponent();

    internal HierarchyTreeItem(HierarchyTree owner, HierarchyTreeItem? parent, Element model, PluginRegistry registry) : this() {
        _owner = owner;
        ParentRow = parent;
        _indent = parent == null ? 0 : Math.Min(48, parent._indent + 12);
        Model = model;
        _registry = registry;
        if (model is PrefabElement) {
            CaptionHost.Child = null;
            CaptionHost.Child = PrefabMark.After(Caption);
        }
        RefreshIcon();
        RefreshPresentation();
        model.PropertyChanged += OnModelChanged;
        if (model is IContainer container)
            container.Children.CollectionChanged += OnChildrenChanged;
    }

    internal void Detach() {
        Model.PropertyChanged -= OnModelChanged;
        if (Model is IContainer container)
            container.Children.CollectionChanged -= OnChildrenChanged;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
        base.OnApplyTemplate(e);
        // FluentAvalonia's unbounded indentation can push deep headers beyond
        // the viewport. Keep its chevron, focus, and selection template intact.
        if (e.NameScope.Find<Grid>("PART_Header") is { } header)
            header.Margin = new Thickness(_indent, 0, 0, 0);
    }

    void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => _owner.UpdateChildren(this, e);

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(PrefabElement.PrefabId))
            RefreshIcon();
        else if (e.PropertyName is not (nameof(Element.Name) or nameof(Element.IsEnabled) or nameof(Element.IsLocked)))
            return;
        RefreshPresentation();
        _owner.RefreshFilter();
    }

    void RefreshIcon() => Icon.Child = _registry.CatalogFor(Model)?.IconFactory?.Invoke() ?? new FluentIcon {
        Icon = FluentIcons.Common.Icon.Apps, FontSize = 16
    };

    string TypeLabel() => InspectorHeader.DisplayName(Model, _registry);

    void RefreshPresentation() {
        string type = TypeLabel();
        string caption = string.IsNullOrWhiteSpace(Model.Name) ? type : Model.Name;
        Caption.Text = caption;
        _path = ParentRow == null ? caption : $"{ParentRow._path} › {caption}";
        bool isRoot = Model.Parent == null;
        bool inheritedDisabled = ParentRow?._enabled == false;
        bool inheritedLocked = ParentRow?._locked == true;
        _enabled = Model.IsEnabled && !inheritedDisabled;
        _locked = Model.IsLocked || inheritedLocked;
        string? disabled = _enabled ? null : Model.IsEnabled ? "上级已停用" : "已停用";
        string? locked = !_locked ? null : Model.IsLocked ? "已锁定" : "上级已锁定";

        // Even an unavailable-on-the-desktop element stays selectable in the tree.
        CaptionHost.Opacity = Icon.Opacity = _enabled ? 1 : 0.55;
        var action = Model.IsEnabled ? "停用" : "启用";
        ToggleEnabledButton.IsVisible = !isRoot;
        ToggleEnabledIcon.Icon = Model.IsEnabled ? FluentIcons.Common.Icon.Eye : FluentIcons.Common.Icon.EyeOff;
        ToggleEnabledButton.Classes.Set("off", !Model.IsEnabled);
        ToolTip.SetTip(ToggleEnabledButton, inheritedDisabled ? $"{action}（上级已停用）" : action);
        AutomationProperties.SetName(ToggleEnabledButton, $"{action} {caption}");

        var lockAction = Model.IsLocked ? "解锁" : "锁定";
        ToggleLockButton.IsVisible = !isRoot && locked != null;
        ToggleLockIcon.Icon = Model.IsLocked ? FluentIcons.Common.Icon.LockClosed : FluentIcons.Common.Icon.LockOpen;
        ToggleLockButton.Classes.Set("on", Model.IsLocked);
        ToolTip.SetTip(ToggleLockButton, inheritedLocked && !Model.IsLocked ? "上级已锁定" : lockAction);
        AutomationProperties.SetName(ToggleLockButton, $"{lockAction} {caption}");

        string details = $"{_path}\n{type}" + (disabled == null ? "" : $" · {disabled}") + (locked == null ? "" : $" · {locked}");
        Details.Text = details;
        AutomationProperties.SetName(this, caption);
        AutomationProperties.SetHelpText(this, details);
        foreach (var child in Items)
            ((HierarchyTreeItem)child!).RefreshPresentation();
    }

    void OnToggleEnabledClick(object? sender, RoutedEventArgs e) {
        if (Model != null && Model.Parent != null)
            _owner.ToggleElementEnabled(Model);
        e.Handled = true;
    }

    void OnToggleLockClick(object? sender, RoutedEventArgs e) {
        if (Model != null && Model.Parent != null)
            _owner.ToggleElementLocked(Model);
        e.Handled = true;
    }

    bool Matches(string term) =>
        Model.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || TypeLabel().Contains(term, StringComparison.OrdinalIgnoreCase)
        || _registry[Model].Id.Contains(term, StringComparison.OrdinalIgnoreCase)
        || _registry.CatalogFor(Model)?.Name.Contains(term, StringComparison.OrdinalIgnoreCase) == true
        || (Model is PrefabElement && (term.Contains("预置", StringComparison.OrdinalIgnoreCase) || term.Contains("prefab", StringComparison.OrdinalIgnoreCase)))
        || (!_enabled && (term is "停用" or "已停用" || term.Equals("disabled", StringComparison.OrdinalIgnoreCase)))
        || (_locked && (term is "锁定" or "已锁定" || term.Equals("locked", StringComparison.OrdinalIgnoreCase)));

    internal bool ApplyFilter(string[] terms, List<HierarchyTreeItem> matches, HashSet<Element> selection, bool expand) {
        _expandedBeforeSearch ??= IsExpanded;
        bool matched = terms.All(Matches);
        if (matched)
            matches.Add(this);
        Caption.FontWeight = matched ? FontWeight.SemiBold : FontWeight.Normal;
        bool childVisible = false;
        foreach (var child in Items)
            childVisible |= ((HierarchyTreeItem)child!).ApplyFilter(terms, matches, selection, expand);
        if (expand && childVisible)
            IsExpanded = true;
        // Keep the actual selection and its ancestors as context, not as hits.
        IsVisible = ParentRow == null || matched || childVisible || selection.Contains(Model);
        return IsVisible;
    }

    internal void ClearFilter() {
        if (_expandedBeforeSearch is { } expanded)
            IsExpanded = expanded;
        _expandedBeforeSearch = null;
        IsVisible = true;
        Caption.FontWeight = FontWeight.Normal;
        foreach (var child in Items)
            ((HierarchyTreeItem)child!).ClearFilter();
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
    internal void BringHeaderIntoView() => Row.BringIntoView();
    internal void SetDragging(bool dragging) => Display.Opacity = dragging ? 0.4 : 1;
    internal void MarkDrop(DropMode mode) {
        DropFrame.IsVisible = mode == DropMode.Into;
        DropLine.IsVisible = mode is DropMode.Before or DropMode.After;
        if (mode == DropMode.Before)
            DropLine.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        else if (mode == DropMode.After)
            DropLine.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
    }
}

internal enum DropMode { None, Before, After, Into }
