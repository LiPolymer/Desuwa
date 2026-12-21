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
        bool toggle = modifiers.HasFlag(KeyModifiers.Control) || _stack!.Multi.IsChecked == true;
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
        DriverParameter? Units(Branch branch) {
            for (var b = branch; b.Key != null; b = _locations[b.Owner].Parent)
                if (ParamOf(b) is { } p && p.UseSlotUnits?.Invoke(At(b.Owner)) != true) return p;
            return null;
        }
        RenderList(_focus, 0);
        if (_rows.Count == 0) window.Layers.Children.Add(ActionRow(FluentGlyph.Add, "添加第一个操作", () => ShowStackPicker(_focus)));

        void AddRow(Control content, int level, Guid id, Branch parent, Branch? into, bool selected) {
            var row = new Border { Margin = new Thickness(level * 18, 0, 0, 0), MinWidth = 318,
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Child = content };
            if (selected) row.Bind(Border.BackgroundProperty, row.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            if (selected || level > 0) {
                row.BorderThickness = new Thickness(2, 0, 0, 0);
                row.Bind(Border.BorderBrushProperty, row.GetResourceObservable(selected ? "AccentFillColorDefaultBrush" : "DividerStrokeColorDefaultBrush"));
            }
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
                var stacks = desc?.Stacks ?? [];
                var parameters = desc?.Parameters.Where(p => p.Drivable && d.Stack(p.StackId).Count > 0).ToArray() ?? [];
                bool expandable = stacks.Length + parameters.Length != 0;
                bool open = _expanded.Contains(d.Id);
                Branch? into = stacks.Length == 1 ? new(d.Id, stacks[0].Id) : null;
                var grip = new Border { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll),
                    Padding = new Thickness(4, 0), Child = MakeIcon(FluentGlyph.ReOrderDotsVertical, 15, true) };
                AttachMove(grip, d.Id);
                var enabled = new CheckBox { MinWidth = 0, Padding = default, IsChecked = d.Enabled, VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(enabled, "启用此层");
                enabled.IsCheckedChanged += (_, _) => {
                    var live = Layers(branch);
                    SetLayers(live.SetItem(index, live[index] with { Enabled = enabled.IsChecked == true }), branch);
                };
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
                output.MaxWidth = 108;
                output.FontSize = 11;
                output.FontFamily = new FontFamily("Consolas");
                _outputs.Add((d.Id, output, null, Units(branch)));
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto"), ColumnSpacing = 2 };
                void Cell(Control c) { Grid.SetColumn(c, line.Children.Count); line.Children.Add(c); }
                Cell(grip); Cell(enabled); Cell(arrow); Cell(name); Cell(output);
                if (into is { } childBranch) Cell(ToolIcon(FluentGlyph.Open, () => FocusBranch(childBranch), "聚焦子树"));
                AddRow(line, level, d.Id, branch, into, _selection.Contains(d.Id));
                if (!open) continue;
                foreach (var s in stacks) {
                    var address = new Branch(d.Id, s.Id);
                    if (stacks.Length == 1) {
                        RenderList(address, level + 1);
                        var add = ActionRow(FluentGlyph.Add, $"添加至{Describe(d)}", () => ShowStackPicker(address), secondary: true);
                        add.IsEnabled = Room(address, d.Stack(s.Id).Count + 1) && Nesting(address) < DriverTree.MaxDepth;
                        AddRow(add, level + 1, Guid.Empty, address, address, false);
                    } else RenderBranch(address, s.Label, null, level + 1);
                }
                foreach (var p in parameters) RenderBranch(new(d.Id, p.StackId), p.Label, p, level + 1);
            }
        }
        void RenderBranch(Branch b, string title, DriverParameter? p, int level) {
            bool open = !_collapsed.Contains(b);
            var toggle = Arrow(open, () => { if (!_collapsed.Add(b)) _collapsed.Remove(b); RefreshStack(); });
            var label = ActionRow(p == null ? FluentGlyph.Layer : FluentGlyph.MathFormula, title, () => SelectBranch(b), secondary: true);
            var result = Label("", secondary: true);
            result.MaxWidth = 90;
            if (p != null) _outputs.Add((b.Owner, result, p, Units(b)));
            var add = ToolIcon(FluentGlyph.Add, () => ShowStackPicker(b), "添加至" + title);
            add.IsEnabled = Room(b, Layers(b).Count + 1) && Nesting(b) < DriverTree.MaxDepth;
            var line = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Left);
            line.Children.Add(toggle);
            line.Children.Add(Row(label, result, add, ToolIcon(FluentGlyph.Open, () => FocusBranch(b), "聚焦子树")));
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
                panel.Add(Parameters(slot, loc.Index, true, loc.Parent, p));
            }
            panel.Add(ActionRow(FluentGlyph.Add, "添加操作", () => ShowStackPicker(b)));
            return;
        }
        if (_selection.Count == 0) {
            panel.Add(Label("操作参数", heading: true));
            panel.Add(Label("单击操作编辑参数，Ctrl 多选，Shift 连选。", secondary: true));
            return;
        }
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        if (_selection.Count == 1) {
            var id = _selection.Single();
            var loc = _locations[id];
            var d = At(id);
            var desc = Descriptor(d);
            var header = Label(Describe(d), heading: true);
            panel.Add(Row(header, Pill($"{DriverMath.KindLabel(loc.Input)} → {DriverMath.KindLabel(Infer(d, loc.Input))}"),
                ToolIcon(FluentGlyph.ArrowSwap, () => ShowStackPicker(loc.Parent, loc.Index), "更换操作"),
                ToolIcon(FluentGlyph.Add, () => ShowStackPicker(loc.Parent, loc.Index, true), "在此层之前插入"),
                ToolIcon(FluentGlyph.Copy, CopySelection, "复制"), ToolIcon(FluentGlyph.Delete, () => Batch(null), "删除")));
            if (desc is { Stacks.Length: > 0 }) {
                var name = new TextBox { Text = d.Name, PlaceholderText = $"名称 · {desc.Label}", MinWidth = 0 };
                name.Classes.Add("driverName");
                void Rename() {
                    if (!_locations.TryGetValue(id, out var pos)) return;
                    var live = At(id);
                    var next = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                    if (next != live.Name) SetLayers(Layers(pos.Parent).SetItem(pos.Index, live with { Name = next }), pos.Parent);
                }
                name.LostFocus += (_, _) => Rename();
                name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(); };
                panel.Add(name);
            }
            if (Missing(d)) panel.Add(Label("存在不可用的操作或变量。", secondary: true));
            if (desc is { Parameters.Length: > 0 }) panel.Add(Parameters(slot, loc.Index, true, loc.Parent));
            if (desc is { Stacks.Length: 1 } && desc.Stacks[0].CanUnwrap != null) {
                var s = desc.Stacks[0];
                var ungroup = _unwrap = ActionButton("解组", () => Ungroup(id, s), "仅在保持计算结果时可解组");
                ungroup.IsEnabled = CanUngroup(d, s);
                actions.Children.Add(ungroup);
            }
        } else {
            panel.Add(Label($"已选择 {_selection.Count} 层", heading: true));
            actions.Children.Add(ActionButton("启用", () => Batch(true)));
            actions.Children.Add(ActionButton("停用", () => Batch(false)));
            actions.Children.Add(ActionButton("复制", CopySelection));
            actions.Children.Add(ActionButton("删除", () => Batch(null)));
        }
        if (!Continuous(out _, out _, out _)) panel.Add(Label("仅同一子栈内连续的操作可以编组或包裹。", secondary: true));
        foreach (var (parent, s) in Wrappers()) {
            var text = parent.TransparentStack == s.Id ? parent.Label : $"包裹为{parent.Label}";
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
        if (e.Key == Key.Delete && _selection.Count > 0) Batch(null);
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
