using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

internal sealed class HierarchyTree : TreeView, IDisposable {
    readonly Dictionary<Element, HierarchyTreeItem> _rows = [];
    readonly TextBox _editor = new() { PlaceholderText = "组件名称" };
    PluginRegistry _registry = null!;
    HierarchyCommands _commands = null!;
    HierarchyTreeItem _root = null!;
    HierarchyTreeItem? _editing;
    string _query = string.Empty;

    IPointer? _pointer;
    HierarchyTreeItem? _pressed;
    Point _origin;
    bool _dragging;
    Drop? _drop;
    readonly record struct Drop(HierarchyTreeItem Row, IContainer Destination, int Index, Thickness Mark);

    protected override Type StyleKeyOverride => typeof(TreeView);

    internal void Initialize(Element root, PluginRegistry registry, HierarchyCommands commands) {
        _commands = commands;
        _registry = registry;
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        AutomationProperties.SetName(this, "场景树");
        AutomationProperties.SetName(_editor, "组件名称");
        _editor.LostFocus += (_, _) => FinishRename(true);
        _editor.KeyDown += OnEditorKeyDown;
        ContextFlyout = CreateMenu();
        _root = CreateRow(root);
        Items.Add(_root);
        SyncSelection(commands.Selection);
    }

    HierarchyTreeItem CreateRow(Element element) {
        var row = new HierarchyTreeItem(this, element, _registry[element.GetType()]);
        _rows.Add(element, row);
        if (element is IContainer container) {
            foreach (var child in container.Children)
                row.Items.Add(CreateRow(child));
        }
        return row;
    }

    void Detach(HierarchyTreeItem row) {
        if (row == _editing)
            FinishRename(false);
        row.Detach();
        _rows.Remove(row.Model);
        foreach (var child in row.Items)
            Detach((HierarchyTreeItem)child!);
    }

    internal void UpdateChildren(HierarchyTreeItem parent, NotifyCollectionChangedEventArgs e) {
        ClearDrag();
        var items = parent.Items;
        if (e.Action == NotifyCollectionChangedAction.Reset) {
            foreach (var item in items)
                Detach((HierarchyTreeItem)item!);
            items.Clear();
        } else if (e.Action == NotifyCollectionChangedAction.Move) {
            var moved = items[e.OldStartingIndex];
            items.RemoveAt(e.OldStartingIndex);
            items.Insert(e.NewStartingIndex, moved);
        } else {
            if (e.OldItems != null) {
                Detach((HierarchyTreeItem)items[e.OldStartingIndex]!);
                items.RemoveAt(e.OldStartingIndex);
            }
            if (e.NewItems != null)
                items.Insert(e.NewStartingIndex, CreateRow((Element)e.NewItems[0]!));
        }
        RefreshFilter();
    }

    internal void Filter(string query) {
        EndInput();
        _query = query.Trim();
        _root.ApplyFilter(_query);
    }

    internal void RefreshFilter() {
        if (_query.Length != 0)
            _root.ApplyFilter(_query);
    }

    // Only user input calls Select. Native selection changes during a move or a
    // remove/add pair must not publish a transient selection to the workspace.
    internal void SyncSelection(IReadOnlyList<Element> selection) {
        ClearDrag();
        if (_editing != null && (selection.Count != 1 || selection[0] != _editing.Model))
            FinishRename(true);
        RefreshFilter();
        for (int i = SelectedItems.Count - 1; i >= 0; i--) {
            var row = (HierarchyTreeItem)SelectedItems[i]!;
            if (!selection.Contains(row.Model) || _rows.GetValueOrDefault(row.Model) != row)
                SelectedItems.RemoveAt(i);
        }
        foreach (var element in selection) {
            if (!_rows.TryGetValue(element, out var row))
                continue;
            Reveal(row);
            if (!SelectedItems.Contains(row))
                SelectedItems.Add(row);
            if (element == selection[^1])
                Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    void Reveal(HierarchyTreeItem row) {
        row.IsVisible = true;
        for (var parent = row.Model.Parent as Element; parent != null; parent = parent.Parent as Element) {
            var ancestor = _rows[parent];
            ancestor.IsVisible = true;
            ancestor.IsExpanded = true;
        }
    }

    FAMenuFlyout CreateMenu() {
        var menu = new FAMenuFlyout();
        FAMenuFlyoutItem Add(string title, Action action) {
            var item = new FAMenuFlyoutItem { Text = title };
            item.Click += (_, _) => {
                menu.Hide();
                action();
            };
            menu.Items.Add(item);
            return item;
        }
        var add = Add("添加组件", _commands.OpenCatalog);
        var rename = Add("重命名", BeginRename);
        var enable = Add("启用", () => _commands.SetEnabled(true));
        var disable = Add("停用", () => _commands.SetEnabled(false));
        menu.Items.Add(new FAMenuFlyoutSeparator());
        var delete = Add("删除", _commands.Delete);
        menu.Opening += (_, _) => {
            var selection = _commands.Selection;
            add.IsEnabled = _commands.AddTarget != null;
            rename.IsEnabled = _commands.CanRename;
            enable.IsVisible = _commands.CanEdit && selection.Any(element => !element.IsEnabled);
            disable.IsVisible = _commands.CanEdit && selection.Any(element => element.IsEnabled);
            delete.IsEnabled = _commands.CanDelete;
        };
        return menu;
    }

    internal void BeginRename() {
        if (!_commands.CanRename || !_rows.TryGetValue(_commands.Selection[0], out var row))
            return;
        EndInput();
        Reveal(row);
        _editing = row;
        _editor.Text = row.Model.Name;
        row.Edit(_editor);
        // Allow the context menu to close and collapsed ancestors to lay out.
        Dispatcher.UIThread.Post(() => {
            if (_editing == row) {
                _editor.BringIntoView();
                _editor.Focus();
                _editor.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    void OnEditorKeyDown(object? sender, KeyEventArgs e) {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        var row = _editing;
        FinishRename(e.Key == Key.Enter);
        row?.Focus();
    }

    void FinishRename(bool commit) {
        if (_editing is not { } row)
            return;
        _editing = null;
        row.EndEdit(_editor);
        if (commit)
            row.Model.Name = _editor.Text ?? string.Empty;
    }

    internal void EndInput() {
        ClearDrag();
        FinishRename(true);
    }

    static bool Extend(KeyModifiers modifiers) => (modifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;

    protected override void OnGotFocus(FocusChangedEventArgs e) {
        if (e.NavigationMethod == NavigationMethod.Directional && e.Source is HierarchyTreeItem row) {
            _commands.Select(row.Model, Extend(e.KeyModifiers));
            e.Handled = true;
        }
    }

    static bool IsHeaderControlEvent(RoutedEventArgs eventArgs) {
        if (eventArgs.Source is not Visual source)
            return false;
        if (source.FindAncestorOfType<TextBox>(includeSelf: true) != null)
            return true;
        if (source.FindAncestorOfType<Button>(includeSelf: true) != null) {
            return eventArgs is not PointerEventArgs pointer ||
                   pointer.GetCurrentPoint(source).Properties.PointerUpdateKind is not
                       (PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased);
        }
        return false;
    }

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs) {
        if (eventArgs.Handled || container is not HierarchyTreeItem row || IsHeaderControlEvent(eventArgs))
            return false;
        if (eventArgs is KeyEventArgs key && ShouldTriggerSelection(row, key)) {
            _commands.Select(row.Model, Extend(key.KeyModifiers));
        } else if (eventArgs is PointerEventArgs e && ShouldTriggerSelection(row, e)) {
            row.Focus();
            bool selected = _commands.Selection.Contains(row.Model);
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind is
                PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased) {
                if (!selected)
                    _commands.Select(row.Model, false);
            } else if (Extend(e.KeyModifiers)) {
                _commands.Select(row.Model, true);
            } else if (e is PointerPressedEventArgs { ClickCount: 2 }) {
                _commands.Select(row.Model, false);
                BeginRename();
            } else {
                // A press on an already selected sibling may start a group drag.
                // Defer reducing that selection to a single row until release.
                if (!selected || e is not PointerPressedEventArgs || !_commands.CanDelete)
                    _commands.Select(row.Model, false);
                if (e is PointerPressedEventArgs && _commands.CanDelete) {
                    _pressed = row;
                    _origin = e.GetPosition(this);
                    _pointer = e.Pointer;
                    _pointer.Capture(this);
                    if (_pointer?.Captured != this)
                        ClearDrag();
                }
            }
        } else {
            return false;
        }
        eventArgs.Handled = true;
        return true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        if (!e.Handled && e.Source is Visual source && GetContainerFromEventSource(source) == null &&
            source.FindAncestorOfType<ScrollBar>(includeSelf: true) == null) {
            EndInput();
            _commands.Select(null, false);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        if (_pointer != null && e.Key == Key.Escape) {
            ClearDrag();
            e.Handled = true;
        } else if (_editing == null) {
            if (SelectedItem == null && e.Key is Key.Up or Key.Down or Key.Left or Key.Right) {
                _commands.Select(_root.Model, false);
                _root.Focus();
                e.Handled = true;
            } else {
                base.OnKeyDown(e);
            }
        }
    }

    Drop? HitDrop(PointerEventArgs e) {
        var point = e.GetPosition(this);
        if (!new Rect(Bounds.Size).Contains(point) || this.InputHitTest(point) is not Visual hit ||
            GetContainerFromEventSource(hit) is not HierarchyTreeItem row)
            return null;
        var y = row.HeaderFraction(e);
        if (row.Model is IContainer container && (row == _root || y is >= 0.25 and <= 0.75)) {
            int end = row.Items.Count;
            return _commands.CanMove(container, end) ? new Drop(row, container, end, new Thickness(2)) : null;
        }
        var parent = row.Model.Parent!;
        bool before = y < 0.5;
        int index = parent.Children.IndexOf(row.Model) + (before ? 0 : 1);
        var mark = before ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
        return _commands.CanMove(parent, index) ? new Drop(row, parent, index, mark) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer)
            return;
        if (!_dragging && Point.Distance(e.GetPosition(this), _origin) < 4)
            return;
        _dragging = true;
        var drop = HitDrop(e);
        if (drop != _drop) {
            _drop?.Row.MarkDrop(default);
            _drop = drop;
            if (drop is { } target)
                target.Row.MarkDrop(target.Mark);
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        e.Handled = true;
        var click = _dragging ? null : _pressed;
        var drop = _dragging ? HitDrop(e) : null;
        ClearDrag();
        if (drop is { } target)
            _commands.Move(target.Destination, target.Index);
        else if (click != null && _commands.Selection.Count > 1)
            _commands.Select(click.Model, false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _pointer && e.Pointer.Captured != this)
            ClearDrag();
    }

    void ClearDrag() {
        var pointer = _pointer;
        _pointer = null;
        _pressed = null;
        _dragging = false;
        _drop?.Row.MarkDrop(default);
        _drop = null;
        if (pointer?.Captured == this)
            pointer.Capture(null);
    }

    public void Dispose() {
        EndInput();
        ContextFlyout?.Hide();
        ContextFlyout = null;
        Detach(_root);
        Items.Clear();
    }
}
