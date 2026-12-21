using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    sealed record TreeRow(Border View, Guid Id, Branch Parent, Branch? Into);
    readonly List<TreeRow> _rows = [];

    void FocusBranch(Branch branch) {
        _focus = branch;
        _stack!.Viewport.Offset = default;
        SelectOnly(Guid.Empty);
        RefreshStack();
    }

    void SelectBranch(Branch branch) {
        SelectOnly(Guid.Empty);
        _selectedBranch = branch;
        Reveal(branch);
        RefreshStack();
    }

    void SelectNode(Guid id, KeyModifiers modifiers) {
        _selectedBranch = null;
        bool toggle = modifiers.HasFlag(KeyModifiers.Control);
        var start = _rows.FindIndex(r => r.Id == _anchor);
        var end = _rows.FindIndex(r => r.Id == id);
        if (modifiers.HasFlag(KeyModifiers.Shift) && _anchor != Guid.Empty && start >= 0 && end >= 0) {
            if (!toggle) _selection.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                if (_rows[i].Id != Guid.Empty && _rows[i].Parent == _rows[end].Parent) _selection.Add(_rows[i].Id);
        } else if (toggle) {
            if (!_selection.Add(id)) _selection.Remove(id);
            _anchor = id;
        } else SelectOnly(id);
        _stack!.InspectorScroll.Offset = default;
        RefreshStack();
    }

    DriverParameter? Units(Branch branch) {
        for (var b = branch; b.Key != null; b = _locations[b.Owner].Parent)
            if (ParamOf(b) is { } p && p.UseSlotUnits?.Invoke(At(b.Owner)) != true) return p;
        return null;
    }

    void RenderTree(DriverStackWindow window, DriverSlot slot) {
        var crumbs = window.Breadcrumbs.Children;
        if (_focus == default) crumbs.Add(Label("驱动器堆栈", heading: true));
        else {
            crumbs.Add(ActionButton("根", () => FocusBranch(default)));
            var path = new Stack<Branch>();
            for (var b = _focus; b.Key != null; b = _locations[b.Owner].Parent) path.Push(b);
            foreach (var b in path) {
                var name = ParamOf(b) != null || Descriptor(At(b.Owner))?.Stacks.Length > 1 ? BranchLabel(b) : Describe(At(b.Owner));
                var crumb = ActionRow(FluentGlyph.ChevronRight, name, () => FocusBranch(b));
                crumb.MaxWidth = 118;
                crumbs.Add(crumb);
            }
            window.Breadcrumbs.LayoutUpdated += EndOfPath;
            void EndOfPath(object? sender, EventArgs args) {
                window.Breadcrumbs.LayoutUpdated -= EndOfPath;
                window.Breadcrumbs.Children.LastOrDefault()?.BringIntoView();
            }
        }
        RenderList(_focus, 0);
        if (_rows.Count == 0) window.Layers.Children.Add(ActionRow(FluentGlyph.Add, "添加第一个操作", () => ShowStackPicker(_focus)));

        void AddRow(Control content, int level, Guid id, Branch parent, Branch? into, bool selected) {
            var row = new Border { Margin = new Thickness(level * 18, 0, 0, 0), MinWidth = 318,
                BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(0, 2, 2, 2),
                CornerRadius = new CornerRadius(5), Child = content };
            if (selected) row.Bind(Border.BackgroundProperty, row.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            if (selected || level > 0)
                row.Bind(Border.BorderBrushProperty, row.GetResourceObservable(selected ? "AccentFillColorDefaultBrush" : "DividerStrokeColorDefaultBrush"));
            _rows.Add(new(row, id, parent, into));
            window.Layers.Children.Add(row);
        }
        Button Arrow(bool open, Action toggle) => ToolIcon(open ? FluentGlyph.ChevronDown : FluentGlyph.ChevronRight,
            toggle, open ? "折叠" : "展开");
        void RenderList(Branch branch, int level) {
            var list = Layers(branch);
            foreach (var index in Indices(slot, branch)) {
                var d = list[index];
                var desc = Descriptor(d);
                var unitsKind = Infer(d, _locations[d.Id].Input);
                var stacks = desc?.Stacks ?? [];
                var parameters = desc?.Parameters.Where(p => p.Drivable && d.Stack(p.StackId).Count > 0).ToArray() ?? [];
                bool expandable = stacks.Length + parameters.Length != 0;
                bool open = _expanded.Contains(d.Id);
                Branch? into = stacks.Length == 1 ? new(d.Id, stacks[0].Id) : null;
                var grip = new Border { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll),
                    Padding = new Thickness(4, 0), Child = MakeIcon(FluentGlyph.ReOrderDotsVertical, 15, true) };
                AttachMove(grip, d.Id);
                var enabled = ToolIcon(d.Enabled ? FluentGlyph.Eye : FluentGlyph.EyeOff, () => {
                    var live = Layers(branch);
                    SetLayers(live.SetItem(index, live[index] with { Enabled = !live[index].Enabled }), branch);
                }, d.Enabled ? "停用此层" : "启用此层");
                enabled.Width = 26;
                Control arrow = expandable ? Arrow(open, () => {
                    if (!_expanded.Add(d.Id)) _expanded.Remove(d.Id);
                    RefreshStack();
                }) : new Border { Width = 28 };
                var modifiers = KeyModifiers.None;
                var name = ActionRow(Missing(d) ? FluentGlyph.Warning : SourceGlyph(d.SourceId), Describe(d),
                    () => SelectNode(d.Id, modifiers), secondary: !d.Enabled);
                name.AddHandler(PointerPressedEvent, (_, e) => modifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                name.DoubleTapped += (_, e) => {
                    if (into is { } child) { FocusBranch(child); e.Handled = true; }
                };
                var output = Label("", secondary: true);
                output.MaxWidth = 116;
                output.FontSize = 11;
                output.FontFamily = new FontFamily("Consolas");
                _outputs.Add((d.Id, output, null, Units(branch)));
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto"), ColumnSpacing = 1 };
                void Cell(Control c) { Grid.SetColumn(c, line.Children.Count); line.Children.Add(c); }
                Cell(grip); Cell(enabled); Cell(arrow); Cell(name);
                Control? summary = null;
                if (desc?.Preview is { } draw)
                    summary = _previousPreviews.GetValueOrDefault(d.Id) is DriverRowPreview previous && previous.CanReuse(d)
                        ? previous
                        : new DriverRowPreview(draw, d, output.Foreground ?? Brushes.Gray) { Width = 76, Height = 20, ClipToBounds = true };
                else if (desc?.Summary is { } describe)
                    summary = Label(describe(d), secondary: true);
                else if (desc?.TransparentStack == null && unitsKind == DriverValueKind.Vector2)
                    summary = _previousPreviews.GetValueOrDefault(d.Id) as DriverSparkline ??
                        new DriverSparkline { Width = 76, Height = 26 };
                if (summary != null) {
                    summary.MaxWidth = 90;
                    summary.IsHitTestVisible = false;
                    _summaries[d.Id] = summary;
                    line.SizeChanged += (_, e) => summary.IsVisible = e.NewSize.Width >= 365;
                }
                Cell(summary ?? new Border());
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0 };
                void Tool(FluentGlyph glyph, Action command, string title) {
                    var tool = ToolIcon(glyph, command, title);
                    tool.Width = 26;
                    buttons.Children.Add(tool);
                }
                if (into is { } childBranch) {
                    Tool(FluentGlyph.Add, () => ShowStackPicker(childBranch), "添加子操作");
                    Tool(FluentGlyph.Open, () => FocusBranch(childBranch), "聚焦子树");
                }
                Tool(FluentGlyph.MoreHorizontal, () => TreeMenu(d.Id, false), "更多操作");
                var right = new Grid { Width = unitsKind == DriverValueKind.Vector2 ? 110 : 82, Children = { output, buttons } };
                output.HorizontalAlignment = HorizontalAlignment.Right;
                buttons.HorizontalAlignment = HorizontalAlignment.Right;
                Cell(right);
                if (_overridden.TryGetValue(d.Id, out var by)) {
                    name.Opacity = .62;
                    ToolTip.SetTip(name, $"输出被「{by}」覆盖");
                }
                void Hover(bool active) {
                    grip.Opacity = active ? 1 : 0;
                    buttons.Opacity = active ? 1 : 0;
                    buttons.IsHitTestVisible = active;
                    output.Opacity = active ? 0 : 1;
                }
                Hover(false);
                line.Background = Brushes.Transparent;
                line.PointerPressed += (_, e) => {
                    if (e.Source == line && e.GetCurrentPoint(line).Properties.IsLeftButtonPressed) {
                        e.Handled = true;
                        SelectNode(d.Id, e.KeyModifiers);
                    }
                };
                line.PointerEntered += (_, _) => Hover(true);
                line.PointerExited += (_, _) => Hover(line.IsKeyboardFocusWithin);
                line.GotFocus += (_, _) => Hover(true);
                line.LostFocus += (_, _) => Hover(line.IsPointerOver);
                line.ContextRequested += (sender, e) => {
                    e.Handled = true;
                    TreeMenu(d.Id, e.TryGetPosition(line, out _));
                };
                AddRow(line, level, d.Id, branch, into, _selection.Contains(d.Id));
                if (!open) continue;
                foreach (var s in stacks) {
                    var address = new Branch(d.Id, s.Id);
                    if (stacks.Length == 1) {
                        RenderList(address, level + 1);
                        var add = ActionRow(FluentGlyph.Add, $"添加至{Describe(d)}", () => ShowStackPicker(address), secondary: true);
                        add.IsEnabled = Room(address, d.Stack(s.Id).Count + 1) && Nesting(address) < DriverTree.MaxDepth;
                        AddRow(add, level + 1, Guid.Empty, address, address, false);
                    } else RenderBranch(address, s.Label, level + 1);
                }
                foreach (var p in parameters) RenderBranch(new(d.Id, p.StackId), p.Label, level + 1);
            }
        }
        void RenderBranch(Branch b, string title, int level) {
            bool open = !_collapsed.Contains(b);
            var toggle = Arrow(open, () => { if (!_collapsed.Add(b)) _collapsed.Remove(b); RefreshStack(); });
            var label = ActionRow(ParamOf(b) == null ? FluentGlyph.Layer : FluentGlyph.MathFormula, title, () => SelectBranch(b), secondary: true);
            var result = Label("", secondary: true);
            result.MaxWidth = 146;
            _outputs.Add((b.Owner, result, b.Key, Units(b)));
            var add = ToolIcon(FluentGlyph.Add, () => ShowStackPicker(b), "添加至" + title);
            add.IsEnabled = Room(b, Layers(b).Count + 1) && Nesting(b) < DriverTree.MaxDepth;
            var line = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Left);
            line.Children.Add(toggle);
            line.Children.Add(Row(label, result, add, ToolIcon(FluentGlyph.Open, () => FocusBranch(b), "聚焦子树")));
            ListenForBranchDrop(line, b);
            AddRow(line, level, Guid.Empty, b, b, _selectedBranch == b);
            if (open) RenderList(b, level + 1);
        }
    }

    void RenderInspector(DriverStackWindow window, DriverSlot slot) {
        var panel = window.Inspector.Children;
        if (_selectedBranch is { } b) {
            var loc = _locations[b.Owner];
            panel.Add(Row(Label(BranchLabel(b), heading: true), ActionButton("聚焦", () => FocusBranch(b))));
            if (ParamOf(b) is { } p) {
                panel.Add(Label("基础值 · 修改不会移除驱动", secondary: true));
                panel.Add(Parameters(slot, loc.Index, loc.Parent, p));
            }
            panel.Add(ActionRow(FluentGlyph.Add, "添加操作", () => ShowStackPicker(b)));
            return;
        }
        if (_selection.Count == 0) {
            panel.Add(Label("操作参数", heading: true));
            panel.Add(Label("单击操作编辑参数，Ctrl 多选，Shift 连选。", secondary: true));
            return;
        }
        if (_selection.Count == 1) {
            var id = _selection.Single();
            var loc = _locations[id];
            var d = At(id);
            var desc = Descriptor(d);
            var title = ActionRow(SourceGlyph(d.SourceId), Describe(d), () => Rename(id), tip: "重命名 (F2)");
            title.FontWeight = FontWeight.SemiBold;
            panel.Add(Row(title, Pill(TypeBadge(d, loc)), ToolIcon(FluentGlyph.MoreHorizontal, () => TreeMenu(id, false), "操作菜单")));
            if (d.Name != null) panel.Add(Label(OperationLabel(d), secondary: true));
            if (Missing(d)) panel.Add(Label("存在不可用的操作或变量。", secondary: true));
            if (_overridden.TryGetValue(id, out var by))
                panel.Add(Label($"输出被「{by}」覆盖，当前仍参与求值。", secondary: true));
            if (desc is { Parameters.Length: > 0 }) panel.Add(Parameters(slot, loc.Index, loc.Parent));
            if (desc is { Stacks.Length: > 1 }) {
                foreach (var child in desc.Stacks) {
                    var address = new Branch(id, child.Id);
                    var result = Label("", secondary: true);
                    result.MaxWidth = 180;
                    _outputs.Add((id, result, child.Id, Units(address)));
                    var line = Row(ActionRow(FluentGlyph.Layer, child.Label, () => SelectBranch(address)),
                        result, ToolIcon(FluentGlyph.Open, () => FocusBranch(address), $"聚焦{child.Label}"));
                    ListenForBranchDrop(line, address);
                    panel.Add(line);
                }
            }
            return;
        }
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        panel.Add(Label($"已选择 {_selection.Count} 层", heading: true));
        actions.Children.Add(ActionButton("启用", () => Batch(true)));
        actions.Children.Add(ActionButton("停用", () => Batch(false)));
        actions.Children.Add(ActionButton("复制", CopySelection));
        actions.Children.Add(ActionButton("删除", () => Batch(null)));
        if (!Continuous(out _, out _, out _)) panel.Add(Label("仅同一子栈内连续的操作可以编组或包裹。", secondary: true));
        foreach (var (parent, s) in Wrappers()) {
            var text = WrapLabel(parent, s);
            actions.Children.Add(ActionRow(FluentGlyph.Layer, text, () => Wrap(parent, s)));
        }
        panel.Add(actions);
    }

    void AttachMove(Border grip, Guid id) {
        var window = _stack!;
        var slot = _stackSlot!;
        Border? marker = null;
        (Branch Branch, int Index)? destination = null;
        Point origin = default;
        bool dragging = false;
        string title = "";
        void Reset() {
            if (marker != null) marker.Opacity = 1;
            marker = null;
            destination = null;
            if (dragging) window.Target.Text = title;
            dragging = false;
        }
        grip.PointerPressed += (_, e) => {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            origin = e.GetPosition(window.Layers);
            title = window.Target.Text ?? "";
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) => {
            if (e.Pointer.Captured != grip) return;
            var point = e.GetPosition(window.Layers);
            if (!dragging && Math.Abs(point.Y - origin.Y) + Math.Abs(point.X - origin.X) < 5) return;
            dragging = true;
            var viewport = window.Viewport;
            var y = e.GetPosition(viewport).Y;
            if (y < 18 || y > viewport.Bounds.Height - 18)
                viewport.Offset = new Vector(viewport.Offset.X, Math.Max(0, viewport.Offset.Y + (y < 18 ? -14 : 14)));
            var row = _rows.FirstOrDefault(r => point.Y <= r.View.Bounds.Bottom);
            Branch branch = _focus;
            int index = Layers(branch).Count;
            string action = "末尾";
            if (row != null) {
                var ratio = (point.Y - row.View.Bounds.Top) / row.View.Bounds.Height;
                if (row.Into is { } into && (row.Id == Guid.Empty || ratio is > .23 and < .77)) {
                    branch = into;
                    index = Layers(branch).Count;
                    action = "移入 " + Describe(At(branch.Owner)) + " › " + BranchLabel(branch);
                } else {
                    branch = row.Parent;
                    index = _locations[row.Id].Index + (ratio > .5 ? 1 : 0);
                    action = (ratio > .5 ? "移到下方 · " : "移到上方 · ") + Describe(At(row.Id));
                }
            }
            if (marker != null) marker.Opacity = 1;
            marker = row?.View;
            if (marker != null) marker.Opacity = .5;
            if (!CanMove(id, branch)) {
                destination = null;
                window.Target.Text = "不可移入自身或超出容量";
                return;
            }
            if (destination == (branch, index)) return;
            destination = (branch, index);
            var preview = Moved(id, branch, index);
            window.Target.Text = TypeMismatch(preview, slot) ? $"类型不匹配 · {action}" : action;
        };
        grip.PointerCaptureLost += (_, _) => Reset();
        grip.PointerReleased += (_, e) => {
            if (e.Pointer.Captured != grip) return;
            var target = destination;
            e.Pointer.Capture(null);
            if (target is { } at) Move(id, at.Branch, at.Index);
            e.Handled = true;
        };
    }

    void CopySelection() {
        _clipboard = SelectedRoots();
        _stack!.Paste.IsEnabled = CanPaste(Destination);
    }

    void OnTreeKey(object? sender, KeyEventArgs e) {
        if (e.Handled || e.Source is TextBox || e.Source is Visual v && v.FindAncestorOfType<TextBox>() != null) return;
        if (e.Key == Key.F2 && _selection.Count == 1) Rename(_selection.Single());
        else if (e.Key == Key.Delete && _selection.Count > 0) Batch(null);
        else if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        else if (e.Key == Key.C && _selection.Count > 0) CopySelection();
        else if (e.Key == Key.V) Paste(Destination);
        else if (e.Key == Key.G && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _selection.Count == 1) {
            var id = _selection.Single();
            if (Descriptor(At(id))?.Stacks is { Length: 1 } slots) Ungroup(id, slots[0]);
        } else if (e.Key == Key.G && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) {
            var (desc, stack) = Wrappers().FirstOrDefault(w => w.Parent.TransparentStack == w.Slot.Id);
            if (desc != null) Wrap(desc, stack);
        } else return;
        e.Handled = true;
    }
}
