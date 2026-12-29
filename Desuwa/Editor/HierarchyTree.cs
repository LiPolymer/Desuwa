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
    readonly List<HierarchyTreeItem> _matches = [];
    readonly TextBox _editor = new() { PlaceholderText = "组件名称" };
    PluginRegistry _registry = null!;
    HierarchyCommands _commands = null!;
    HierarchyTreeItem _root = null!;
    HierarchyTreeItem? _editing;
    string[] _terms = [];

    internal event Action? SearchChanged;
    internal bool IsSearching => _terms.Length != 0;
    internal int MatchCount => _matches.Count;
    internal int MatchNumber => SelectionRow is { } row ? _matches.IndexOf(row) + 1 : 0;

    IPointer? _pointer;
    HierarchyTreeItem? _pressed;
    Point _origin;
    bool _dragging;
    Drop? _drop;
    Point _lastDragPoint;
    DispatcherTimer? _autoScroll;
    readonly List<HierarchyTreeItem> _draggedRows = [];
    readonly record struct Drop(HierarchyTreeItem Row, IContainer Destination, int Index, DropMode Mode);

    internal void ToggleElementEnabled(Element element) => _commands.SetElementEnabled(element, !element.IsEnabled);
    internal void ToggleElementLocked(Element element) => _commands.SetElementLocked(element, !element.IsLocked);

    protected override Type StyleKeyOverride => typeof(TreeView);

    internal void Initialize(Element root, PluginRegistry registry, HierarchyCommands commands,
        Func<bool> canDuplicate, Action duplicateSelection) {
        _commands = commands;
        _registry = registry;
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        AutomationProperties.SetName(this, "场景树");
        AutomationProperties.SetName(_editor, "组件名称");
        _editor.LostFocus += (_, _) => FinishRename(true);
        _editor.KeyDown += OnEditorKeyDown;
        ContextFlyout = CreateMenu(canDuplicate, duplicateSelection);
        _root = CreateRow(root);
        Items.Add(_root);
        SyncSelection(commands.Selection);
    }

    HierarchyTreeItem CreateRow(Element element, HierarchyTreeItem? parent = null) {
        var row = new HierarchyTreeItem(this, parent, element, _registry);
        _rows.Add(element, row);
        if (element is IContainer container) {
            foreach (var child in container.Children)
                row.Items.Add(CreateRow(child, row));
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
                items.Insert(e.NewStartingIndex, CreateRow((Element)e.NewItems[0]!, parent));
        }
        RefreshFilter();
    }

    internal void Filter(string query) {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (_terms.SequenceEqual(terms, StringComparer.OrdinalIgnoreCase))
            return;
        EndInput();
        _terms = terms;
        if (IsSearching) {
            RefreshFilter();
        } else {
            _matches.Clear();
            _root.ClearFilter();
            // Restore the user's tree, but keep the item they just located in view.
            if (SelectionRow is { } row)
                BringToRow(row);
            SearchChanged?.Invoke();
        }
    }

    internal void RefreshFilter(bool expand = true) {
        if (!IsSearching)
            return;
        _matches.Clear();
        var selection = _commands.Selection.ToHashSet();
        _root.ApplyFilter(_terms, _matches, selection, expand);
        SearchChanged?.Invoke();
    }

    HierarchyTreeItem? SelectionRow =>
        _commands.Selection.Count == 0 ? null : _rows.GetValueOrDefault(_commands.Selection[^1]);

    internal void StepSearch(bool backwards) {
        if (_matches.Count == 0)
            return;
        int current = MatchNumber - 1;
        int next = current < 0 ? (backwards ? _matches.Count - 1 : 0)
            : (current + (backwards ? -1 : 1) + _matches.Count) % _matches.Count;
        var row = _matches[next];
        _commands.Select(row.Model, false);
        BringToRow(row);
    }

    internal void FocusSearchResult(bool backwards) {
        var selected = SelectionRow;
        if (IsSearching && _matches.Count == 0)
            return;
        int number = MatchNumber;
        var row = !IsSearching ? selected ?? _root :
            number != 0 ? _matches[number - 1] : (backwards ? _matches[^1] : _matches[0]);
        if (row != selected)
            _commands.Select(row.Model, false);
        BringToRow(row, focus: true);
    }

    internal void FocusSelection() {
        if (SelectionRow is { } row)
            BringToRow(row, focus: true);
        else
            Focus();
    }

    // Only user input calls Select. Native selection changes during a move or a
    // remove/add pair must not publish a transient selection to the workspace.
    internal void SyncSelection(IReadOnlyList<Element> selection) {
        // Selecting the pressed row must not remove the previous search context
        // from under the pointer before we know whether the user is dragging.
        bool pressingRow = _pressed != null && _pointer == null;
        if (!pressingRow)
            ClearDrag();
        if (_editing != null && (selection.Count != 1 || selection[0] != _editing.Model))
            FinishRename(true);
        if (pressingRow && IsSearching)
            SearchChanged?.Invoke();
        else
            RefreshFilter(expand: false);
        for (int i = SelectedItems.Count - 1; i >= 0; i--) {
            var row = (HierarchyTreeItem)SelectedItems[i]!;
            if (!selection.Contains(row.Model) || _rows.GetValueOrDefault(row.Model) != row)
                SelectedItems.RemoveAt(i);
        }
        foreach (var element in selection) {
            if (!_rows.TryGetValue(element, out var row))
                continue;
            if (!SelectedItems.Contains(row))
                SelectedItems.Add(row);
            if (element == selection[^1] && !pressingRow)
                BringToRow(row);
        }
    }

    internal bool Busy => _editing != null || _pressed != null || _pointer != null;

    internal void RevealElement(Element element) {
        if (!_rows.TryGetValue(element, out var row))
            throw new InvalidOperationException("Element not in the hierarchy.");
        BringToRow(row);
    }

    void BringToRow(HierarchyTreeItem row, bool focus = false) {
        Reveal(row);
        var focusManager = focus ? TopLevel.GetTopLevel(this)?.FocusManager : null;
        var previousFocus = focusManager?.GetFocusedElement();
        if (focus && row.Focus(NavigationMethod.Tab))
            focus = false;
        Dispatcher.UIThread.Post(() => {
            if (_rows.GetValueOrDefault(row.Model) != row || !row.IsEffectivelyVisible)
                return;
            row.BringHeaderIntoView();
            if (focus && focusManager?.GetFocusedElement() == previousFocus)
                row.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    void Reveal(HierarchyTreeItem row) {
        row.IsVisible = true;
        for (var ancestor = row.ParentRow; ancestor != null; ancestor = ancestor.ParentRow) {
            ancestor.IsVisible = true;
            ancestor.IsExpanded = true;
        }
    }

    FAMenuFlyout CreateMenu(Func<bool> canDuplicate, Action duplicateSelection) {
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
        var duplicate = Add("创建副本", duplicateSelection);
        var enable = Add("启用", () => _commands.SetEnabled(true));
        var disable = Add("停用", () => _commands.SetEnabled(false));
        var lockItem = Add("锁定", () => _commands.SetLocked(true));
        var unlockItem = Add("解锁", () => _commands.SetLocked(false));
        var prefabSep = new FAMenuFlyoutSeparator();
        menu.Items.Add(prefabSep);
        var savePrefab = Add("保存为预置…", () => {
            if (_commands.Prefabs is { } pf && _commands.Owner is { } owner && _commands.Selection.Count == 1)
                _ = pf.SaveAsPrefabAsync(_commands.Selection[0], owner);
        });
        var editPrefab = Add("编辑预置", () => {
            if (_commands.Prefabs is { } pf && _commands.Selection is [Desuwa.Framework.Prefabs.PrefabElement pe])
                pf.EditPrefab(pe);
        });
        var copyPrefab = Add("另存并切换…", () => {
            if (_commands.Prefabs is { } pf && _commands.Owner is { } owner &&
                _commands.Selection is [Desuwa.Framework.Prefabs.PrefabElement pe])
                _ = pf.CopyAndSwitchAsync(pe, owner);
        });
        var unpackPrefab = Add("解包为普通组件", () => {
            if (_commands.Prefabs is { } pf && _commands.Owner is { } owner &&
                _commands.Selection is [Desuwa.Framework.Prefabs.PrefabElement pe])
                _ = pf.UnpackAsync(pe, owner);
        });
        var promotePrefab = Add("保存到我的预置库", () => {
            if (_commands.Prefabs is { } pf && _commands.Owner is { } owner &&
                _commands.Selection is [Desuwa.Framework.Prefabs.PrefabElement pe])
                _ = pf.PromoteToGlobalAsync(pe, owner);
        });
        menu.Items.Add(new FAMenuFlyoutSeparator());
        var delete = Add("删除", _commands.Delete);
        menu.Opening += (_, _) => {
            var selection = _commands.Selection;
            add.IsEnabled = _commands.AddTarget != null;
            rename.IsEnabled = _commands.CanRename;
            duplicate.IsEnabled = canDuplicate();
            enable.IsVisible = _commands.CanDelete && selection.Any(element => !element.IsEnabled);
            disable.IsVisible = _commands.CanDelete && selection.Any(element => element.IsEnabled);
            lockItem.IsVisible = _commands.CanDelete && selection.Any(element => !element.IsLocked);
            unlockItem.IsVisible = _commands.CanDelete && selection.Any(element => element.IsLocked);
            var pf = _commands.Prefabs;
            bool isPrefabSelected = selection.Count == 1 && selection[0] is Desuwa.Framework.Prefabs.PrefabElement;
            prefabSep.IsVisible = pf != null;
            savePrefab.IsVisible = pf != null && !isPrefabSelected;
            savePrefab.IsEnabled = pf?.CanSaveAsPrefab(selection) == true;
            copyPrefab.IsVisible = pf?.CanCopyAndSwitch(selection) == true;
            editPrefab.IsVisible = pf != null && isPrefabSelected && !copyPrefab.IsVisible;
            editPrefab.IsEnabled = pf?.CanEditPrefab(selection) == true;
            unpackPrefab.IsVisible = pf != null && isPrefabSelected;
            unpackPrefab.IsEnabled = pf?.CanUnpack(selection) == true;
            promotePrefab.IsVisible = pf?.CanPromoteToGlobal(selection) == true;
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
            } else if (e is PointerPressedEventArgs && row != _root) {
                // A press on an already selected sibling may start a group drag.
                // Defer reducing that selection to a single row until release.
                _pressed = row;
                _origin = e.GetPosition(this);
                if (!selected)
                    _commands.Select(row.Model, false);
                if (_pressed == row && _commands.CanDelete) {
                    _pointer = e.Pointer;
                    _pointer.Capture(this);
                    if (_pointer?.Captured != this)
                        ClearDrag();
                } else {
                    ClearDrag();
                }
            } else {
                _commands.Select(row.Model, false);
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
                if (IsSearching && e.Key is Key.Up or Key.Down)
                    FocusSearchResult(e.Key == Key.Up);
                else {
                    _commands.Select(_root.Model, false);
                    _root.Focus();
                }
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
            return _commands.CanMove(container, end) ? new Drop(row, container, end, DropMode.Into) : null;
        }
        var parent = row.Model.Parent!;
        bool before = y < 0.5;
        int index = parent.Children.IndexOf(row.Model) + (before ? 0 : 1);
        return _commands.CanMove(parent, index) ? new Drop(row, parent, index, before ? DropMode.Before : DropMode.After) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer)
            return;
        if (!_dragging && Point.Distance(e.GetPosition(this), _origin) < 4)
            return;
        _lastDragPoint = e.GetPosition(this);
        if (!_dragging) {
            _dragging = true;
            foreach (var model in _commands.Selection) {
                if (_rows.TryGetValue(model, out var selectedRow)) {
                    selectedRow.SetDragging(true);
                    _draggedRows.Add(selectedRow);
                }
            }
            StartAutoScroll();
        }
        var drop = HitDrop(e);
        if (drop != _drop) {
            _drop?.Row.MarkDrop(DropMode.None);
            _drop = drop;
            if (drop is { } target)
                target.Row.MarkDrop(target.Mode);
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

    void StartAutoScroll() {
        _autoScroll ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _autoScroll.Tick -= OnAutoScrollTick;
        _autoScroll.Tick += OnAutoScrollTick;
        _autoScroll.Start();
    }

    void StopAutoScroll() {
        if (_autoScroll == null) return;
        _autoScroll.Stop();
        _autoScroll.Tick -= OnAutoScrollTick;
    }

    void OnAutoScrollTick(object? sender, EventArgs e) {
        if (!_dragging || this.FindDescendantOfType<ScrollViewer>() is not { } scroll)
            return;
        const double edge = 28;
        const double step = 14;
        double delta = _lastDragPoint.Y < edge ? -step
            : _lastDragPoint.Y > Bounds.Height - edge ? step : 0;
        if (delta == 0)
            return;
        double max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        double next = Math.Clamp(scroll.Offset.Y + delta, 0, max);
        if (Math.Abs(next - scroll.Offset.Y) > 0.5)
            scroll.Offset = new Vector(scroll.Offset.X, next);
    }

    void ClearDrag() {
        StopAutoScroll();
        var pointer = _pointer;
        bool wasPressed = _pressed != null;
        _pointer = null;
        _pressed = null;
        _dragging = false;
        _drop?.Row.MarkDrop(DropMode.None);
        _drop = null;
        foreach (var dragged in _draggedRows)
            dragged.SetDragging(false);
        _draggedRows.Clear();
        if (pointer?.Captured == this)
            pointer.Capture(null);
        if (wasPressed)
            RefreshFilter(expand: false);
    }

    public void Dispose() {
        EndInput();
        ContextFlyout?.Hide();
        ContextFlyout = null;
        Detach(_root);
        Items.Clear();
    }
}
