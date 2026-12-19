using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Services;
using Desuwa.ViewModels;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Views;

internal sealed partial class AssetGroupTree : UserControl {
    readonly AssetLibrary _library;
    readonly AssetPageViewModel? _manager;
    readonly GroupView _tree;
    readonly Row _ungrouped;
    readonly Dictionary<Guid, Row> _rows = [];
    HashSet<Guid> _expanded = [];
    IReadOnlyList<AssetGroup> _groups = [];
    bool _refreshing;
    Action? _cancelEdit;
    IPointer? _pointer;
    Row? _pressed, _target;
    Point _origin;
    bool _dragging;

    internal event Action<Guid?>? Chosen;

    internal IEnumerable<Guid> Expanded {
        get => _expanded;
        set {
            _expanded = value.ToHashSet();
            foreach (var (id, row) in _rows)
                row.IsExpanded = _expanded.Contains(id);
        }
    }

    internal AssetGroupTree(AssetLibrary library, AssetPageViewModel? manager) : this(library, manager, null) { }

    AssetGroupTree(AssetLibrary library, AssetPageViewModel? manager, Guid? excluded) {
        _library = library;
        _manager = manager;
        InitializeComponent();
        TreeHost.Child = _tree = new GroupView(this);
        AutomationProperties.SetName(_tree, "我的分组");
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
        _ungrouped = new Row(null, excluded == null ? "未分组" : "顶层");
        _tree.Items.Add(_ungrouped);
        _tree.SelectionChanged += (_, _) => {
            if (!_refreshing && _tree.SelectedItem is Row row)
                Chosen?.Invoke(row.Group?.Id);
        };
        _tree.AddHandler(TreeViewItem.ExpandedEvent, ExpansionChanged, RoutingStrategies.Bubble);
        _tree.AddHandler(TreeViewItem.CollapsedEvent, ExpansionChanged, RoutingStrategies.Bubble);
        _tree.AddHandler(KeyDownEvent, OnTreeKey, RoutingStrategies.Tunnel);
        AddGroup.IsVisible = manager != null;
        if (manager == null)
            return;
        AddGroup.Click += (_, _) => Edit(null, _tree.SelectedItem is Row { Group: not null } selected ? selected : null);
        _tree.ContextRequested += ShowMenu;
        DragDrop.SetAllowDrop(_tree, true);
        DragDrop.AddDragEnterHandler(_tree, OnTransfer);
        DragDrop.AddDragOverHandler(_tree, OnTransfer);
        DragDrop.AddDragLeaveHandler(_tree, (_, _) => Mark(null));
        DragDrop.AddDropHandler(_tree, OnTransfer);
        Unloaded += (_, _) => {
            _cancelEdit?.Invoke();
            ClearDrag();
        };
    }

    void ExpansionChanged(object? sender, RoutedEventArgs e) {
        if (e.Source is not Row { Group: { } group } row)
            return;
        if (row.IsExpanded)
            _expanded.Add(group.Id);
        else
            _expanded.Remove(group.Id);
    }

    internal void Refresh(IReadOnlyDictionary<Guid, int> counts, int ungrouped, Guid? current, bool active) {
        UpdateTree(current, active, null);
        _ungrouped.Count = ungrouped;
        foreach (var (id, row) in _rows)
            row.Count = counts.GetValueOrDefault(id);
    }

    void UpdateTree(Guid? current, bool active, Guid? excluded) {
        var groups = _library.Groups;
        _refreshing = true;
        try {
            // Metadata edits publish a new catalog too. Keep the actual row controls, focus and editor intact.
            if (_groups != groups && !_groups.SequenceEqual(groups)) {
                ClearDrag();
                _cancelEdit?.Invoke();
                _tree.SelectedItem = null;
                _tree.Items.Clear();
                _tree.Items.Add(_ungrouped);
                _rows.Clear();
                var children = groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToLookup(g => g.ParentId);
                AddChildren(_tree, null);
                _expanded.RemoveWhere(id => !_rows.ContainsKey(id));

                void AddChildren(ItemsControl parent, Guid? parentId) {
                    foreach (var group in children[parentId]) {
                        if (group.Id == excluded)
                            continue;
                        var row = new Row(group, _library.GroupPath(group.Id)) { IsExpanded = _expanded.Contains(group.Id) };
                        _rows.Add(group.Id, row);
                        parent.Items.Add(row);
                        AddChildren(row, group.Id);
                    }
                }
            }
            _groups = groups;
            var selected = !active ? null : current is { } id ? _rows.GetValueOrDefault(id) : _ungrouped;
            if (_tree.SelectedItem != selected) {
                Reveal(selected?.Group?.ParentId);
                _tree.SelectedItem = selected;
                selected?.BringIntoView();
            }
            if (_manager != null) {
                var addTip = selected?.Group is { } parent ? $"在“{parent.Name}”下新建子分组" : "新建顶层分组";
                ToolTip.SetTip(AddGroup, addTip);
                AutomationProperties.SetName(AddGroup, addTip);
            }
        } finally {
            _refreshing = false;
        }
    }

    void Reveal(Guid? id) {
        while (id is { } key && _rows.TryGetValue(key, out var row)) {
            row.IsExpanded = true;
            id = row.Group!.ParentId;
        }
    }

    void Choose(Row row) {
        if (row == _tree.SelectedItem)
            Chosen?.Invoke(row.Group?.Id);
        else
            _tree.SelectedItem = row;
    }

    void OnTreeKey(object? sender, KeyEventArgs e) {
        if (_pointer != null && e.Key == Key.Escape) {
            ClearDrag();
        } else if (e.Source is Row row && e.Key is Key.Enter or Key.Space) {
            Choose(row);
        } else if (_manager != null && e.Key == Key.F2 && e.Source is Row { Group: not null } rename) {
            Edit(rename, null);
        } else {
            return;
        }
        e.Handled = true;
    }

    void ShowMenu(object? sender, ContextRequestedEventArgs e) {
        if (_manager!.IsBusy || _cancelEdit != null || FindRow(e.Source) is not { } row)
            return;
        e.Handled = true;
        var menu = new FAMenuFlyout();
        void Add(string text, Action action) {
            var item = new FAMenuFlyoutItem { Text = text };
            item.Click += (_, _) => {
                menu.Hide();
                action();
            };
            menu.Items.Add(item);
        }
        if (row.Group is { } group) {
            Add("新建子分组", () => Edit(null, row));
            Add("重命名", () => Edit(row, null));
            Add("移动到…", async () => {
                var result = await PickAsync(_manager.Owner, _library, group.ParentId, group.Id);
                if (result.Accepted && result.Id != group.ParentId)
                    await MoveAsync(group, result.Id);
            });
            menu.Items.Add(new FAMenuFlyoutSeparator());
            Add("删除分组…", async () => await DeleteAsync(row, group));
        } else {
            Add("新建顶层分组", () => Edit(null, null));
        }
        menu.ShowAt(row.Label, e.TryGetPosition(row, out _));
    }

    void Edit(Row? rename, Row? parent) {
        if (_manager!.IsBusy)
            return;
        _cancelEdit?.Invoke();
        var input = new TextBox { Text = rename?.Group?.Name, PlaceholderText = "分组名称", FontSize = 13, Padding = new Thickness(5, 3) };
        AutomationProperties.SetName(input, "分组名称");
        ItemsControl container = parent == null ? _tree : parent;
        TreeViewItem target = rename ?? new TreeViewItem { Focusable = false };
        target.Header = input;
        if (rename == null) {
            container.Items.Insert(parent == null ? 1 : 0, target);
            Reveal(parent?.Group?.Id);
        }
        _cancelEdit = () => Finish(false);
        input.LostFocus += (_, _) => Finish(true);
        input.KeyDown += (_, e) => {
            if (e.Key is Key.Enter or Key.Escape) {
                e.Handled = true;
                Finish(e.Key == Key.Enter);
            }
        };
        Dispatcher.UIThread.Post(() => {
            if (target.Header != input)
                return;
            input.BringIntoView();
            input.Focus();
            input.SelectAll();
        }, DispatcherPriority.Loaded);

        async void Finish(bool save) {
            if (target.Header != input)
                return;
            _cancelEdit = null;
            var name = input.Text?.Trim();
            target.Header = rename?.Label;
            if (rename == null)
                container.Items.Remove(target);
            if (!save || string.IsNullOrEmpty(name) || name == rename?.Group?.Name)
                return;
            if (rename?.Group is { } group) {
                await _manager.RunAsync("正在重命名分组…", token => _library.RenameGroupAsync(group.Id, name, token));
            } else {
                Guid created = default;
                if (await _manager.RunAsync("正在新建分组…", async token =>
                        created = await _library.CreateGroupAsync(parent?.Group?.Id, name, token)))
                    Chosen?.Invoke(created);
            }
        }
    }

    async Task DeleteAsync(Row row, AssetGroup group) {
        var message = group.ParentId == null
            ? "直属素材将移至“未分组”，子分组将移至顶层。"
            : "直属素材和子分组将移至上一级。";
        var result = await new FAContentDialog {
            Title = "删除分组？",
            Content = new TextBlock { Text = $"将删除分组“{group.Name}”。{message}不会删除任何素材。", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(_manager!.Owner);
        if (result != FAContentDialogResult.Primary)
            return;
        var selected = _tree.SelectedItem == row;
        if (await _manager.RunAsync("正在删除分组…", token => _library.DeleteGroupAsync(group.Id, token)) && selected)
            Chosen?.Invoke(group.ParentId);
    }

    async Task MoveAsync(AssetGroup group, Guid? parentId) {
        if (await _manager!.RunAsync("正在移动分组…", token => _library.MoveGroupAsync(group.Id, parentId, token)))
            Reveal(parentId);
    }

    static Row? FindRow(object? source) => (source as Visual)?.FindAncestorOfType<Row>(includeSelf: true);

    void Mark(Row? row) {
        if (_target == row)
            return;
        _target?.Label.Classes.Remove("drop");
        _target = row;
        row?.Label.Classes.Add("drop");
    }

    // A group drag is local to this tree. Defer navigation until release so that pressing a row
    // doesn't change the filter or close the compact navigation popup before the drag starts.
    Row? HitTarget(PointerEventArgs e) {
        var point = e.GetPosition(this);
        if (!new Rect(Bounds.Size).Contains(point) || this.InputHitTest(point) is not Visual hit)
            return null;
        var row = FindRow(hit);
        if (row == null && hit.FindAncestorOfType<Grid>(includeSelf: true) == Heading)
            row = _ungrouped;
        if (row == null || row.Group?.Id == _pressed!.Group!.ParentId)
            return null;
        for (var ancestor = row; ancestor != null; ancestor = ancestor.Group?.ParentId is { } id ? _rows[id] : null) {
            if (ancestor == _pressed)
                return null;
        }
        return row;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer || !_dragging && Point.Distance(e.GetPosition(this), _origin) < 5)
            return;
        _dragging = true;
        Mark(HitTarget(e));
        e.Handled = true;
    }

    protected override async void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        e.Handled = true;
        var pressed = _pressed!;
        var dragging = _dragging;
        var target = dragging ? HitTarget(e) : null;
        ClearDrag();
        if (target != null)
            await MoveAsync(pressed.Group!, target.Group?.Id);
        else if (!dragging)
            Choose(pressed);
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
        Mark(null);
        if (pointer?.Captured == this)
            pointer.Capture(null);
    }

    async void OnTransfer(object? sender, DragEventArgs e) {
        if (FindRow(e.Source) is not { } row)
            return;
        // Own the entire routed operation here, including rejected moves. The window otherwise
        // imports file drops into the current group instead of this specific destination.
        e.Handled = true;
        _manager!.IsDragOver = false;
        var allowed = e.DragEffects;
        e.DragEffects = DragDropEffects.None;
        AssetMove? move = null;
        if (!_manager.IsBusy && _cancelEdit == null) {
            if (e.DataTransfer.Contains(AssetMove.Format)) {
                move = e.DataTransfer.TryGetValue(AssetMove.Format);
                if (move?.Library == _library)
                    e.DragEffects = allowed & DragDropEffects.Move;
            } else if (e.DataTransfer.Contains(DataFormat.File)) {
                e.DragEffects = allowed & DragDropEffects.Copy;
            }
        }
        var dropping = e.RoutedEvent == DragDrop.DropEvent;
        Mark(!dropping && e.DragEffects != DragDropEffects.None ? row : null);
        if (!dropping || e.DragEffects == DragDropEffects.None)
            return;
        var id = row.Group?.Id;
        if (move != null) {
            await _manager.RunAsync("正在移动素材…", token => _library.MoveAssetsAsync(move.Ids, id, token));
        } else {
            string[] paths;
            try {
                paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath() ?? "").ToArray() ?? [];
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException) {
                e.DragEffects = DragDropEffects.None;
                await new FAContentDialog { Title = "无法读取拖入的文件", Content = ex.Message, CloseButtonText = "关闭" }.ShowAsync(_manager.Owner);
                return;
            }
            await _manager.DropAsync(paths, id);
        }
    }

    internal static async Task<(bool Accepted, Guid? Id)> PickAsync(Window owner, AssetLibrary library,
        Guid? current, Guid? excluded = null) {
        var tree = new AssetGroupTree(library, null, excluded);
        tree.UpdateTree(current, true, excluded);
        var dialog = new FAContentDialog {
            Title = excluded == null ? "移动素材到分组" : "移动分组到",
            Content = new ScrollViewer {
                Content = tree, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Width = Math.Clamp(owner.Bounds.Width - 112, 230, 360), MaxHeight = Math.Clamp(owner.Bounds.Height - 232, 140, 420)
            },
            PrimaryButtonText = "移动", CloseButtonText = "取消", DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = tree._tree.SelectedItem != null
        };
        tree.Chosen += _ => dialog.IsPrimaryButtonEnabled = true;
        var result = await dialog.ShowAsync(owner);
        return (result == FAContentDialogResult.Primary, (tree._tree.SelectedItem as Row)?.Group?.Id);
    }

    sealed class GroupView(AssetGroupTree owner) : TreeView {
        protected override Type StyleKeyOverride => typeof(TreeView);

        public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs) {
            if (eventArgs is not PointerEventArgs { Handled: false, Source: Visual source } e || container is not Row row ||
                source.FindAncestorOfType<Button>(includeSelf: true) != null || source.FindAncestorOfType<TextBox>(includeSelf: true) != null ||
                !ShouldTriggerSelection(row, e) || e.GetCurrentPoint(this).Properties.PointerUpdateKind is not
                    (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased))
                return false;
            e.Handled = true;
            row.Focus();
            if (owner._manager != null && row.Group != null && e is PointerPressedEventArgs) {
                owner._pointer = e.Pointer;
                owner._pressed = row;
                owner._origin = e.GetPosition(owner);
                e.Pointer.Capture(owner);
            } else {
                owner.Choose(row);
            }
            return true;
        }
    }

    sealed class Row : TreeViewItem {
        readonly TextBlock _count = new() { FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
        internal AssetGroup? Group { get; }
        internal Border Label { get; } = new() { Classes = { "groupTarget" }, MinHeight = 30 };
        internal int Count {
            get;
            set {
                if (field != value) {
                    field = value;
                    _count.Text = value.ToString();
                }
            }
        } = -1;
        protected override Type StyleKeyOverride => typeof(TreeViewItem);

        internal Row(AssetGroup? group, string path) {
            Group = group;
            var caption = new TextBlock { Text = group?.Name ?? path, FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(caption, 1);
            Grid.SetColumn(_count, 2);
            Label.Child = new Grid {
                ColumnDefinitions = new ColumnDefinitions("16,*,Auto"), ColumnSpacing = 6,
                Children = {
                    new FluentIcon { Icon = group == null ? Icon.Box : Icon.Folder, FontSize = 16, VerticalAlignment = VerticalAlignment.Center }, caption, _count
                }
            };
            Header = Label;
            ToolTip.SetTip(Label, path);
            AutomationProperties.SetName(this, path);
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
            base.OnApplyTemplate(e);
            if (e.NameScope.Find<Grid>("PART_Header") is { } header)
                header.Margin = new Thickness(Math.Min(48, Level * 12), 0, 0, 0);
        }
    }
}
