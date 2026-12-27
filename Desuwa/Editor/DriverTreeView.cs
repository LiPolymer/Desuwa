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
using Desuwa.Framework.Plugins;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

internal sealed partial class DriverSlotButton {
    sealed record TreeRow(Border View, Guid Id, Branch Parent, Branch? Into, int Level);
    readonly List<TreeRow> _rows = [];
    Action? _cancelDrag;
    Action? _cancelRename;
    bool _inTransientInspector;

    bool HandleEscape() {
        if (_cancelDrag != null) {
            _cancelDrag();
            return true;
        }
        if (_cancelRename != null) {
            _cancelRename();
            return true;
        }
        if (_inTransientInspector) {
            RefreshStack();
            return true;
        }
        return false;
    }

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

    ModelField? Units(Branch branch) {
        for (var b = branch; b.Key != null; b = _locations[b.Owner].Parent)
            if (ParamOf(b) is { } p && p.UseSlotUnits?.Invoke(At(b.Owner)) != true) return p;
        return null;
    }

    void RenderTree(DriverStackWindow window) {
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

        Border AddRow(Control content, int level, Guid id, Branch parent, Branch? into, bool selected) {
            var row = new Border { Margin = new Thickness(level * 18, 0, 0, 0), MinWidth = 318,
                BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(0, 2, 2, 2),
                CornerRadius = new CornerRadius(5), Child = content };
            if (selected) row.Bind(Border.BackgroundProperty, row.GetResourceObservable("SubtleFillColorSecondaryBrush"));
            if (selected || level > 0)
                row.Bind(Border.BorderBrushProperty, row.GetResourceObservable(selected ? "AccentFillColorDefaultBrush" : "DividerStrokeColorDefaultBrush"));
            _rows.Add(new(row, id, parent, into, level));
            window.Layers.Children.Add(row);
            return row;
        }
        Button Arrow(bool open, Action toggle, bool hasIssue = false) {
            var button = ToolIcon(
                open ? FluentGlyph.ChevronDown : hasIssue ? FluentGlyph.Warning : FluentGlyph.ChevronRight,
                toggle,
                open ? "折叠" : hasIssue ? "展开（内部有异常）" : "展开");
            if (!open && hasIssue)
                button.Bind(ForegroundProperty, button.GetResourceObservable("SystemFillColorCautionBrush"));
            return button;
        }
        void RenderList(Branch branch, int level) {
            foreach (var d in Layers(branch)) {
                var desc = Descriptor(d);
                var unitsKind = Infer(d, _locations[d.Id].Input);
                var stacks = desc?.Stacks ?? [];
                var parameters = d.GetFields().Where(p => p.Drivable && d.Stack(p.Id).Count > 0).ToArray();
                bool expandable = stacks.Length + parameters.Length != 0;
                bool open = _expanded.Contains(d.Id);
                Branch? into = stacks.Length == 1 ? new(d.Id, stacks[0].Id) : null;
                var grip = new Border { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll),
                    Padding = new Thickness(4, 0), Child = MakeIcon(FluentGlyph.ReOrderDotsVertical, 15, true) };
                AttachMove(grip, d.Id);
                var enabled = ToolIcon(d.IsEnabled ? FluentGlyph.Eye : FluentGlyph.EyeOff,
                    () => d.IsEnabled = !d.IsEnabled, d.IsEnabled ? "停用此层" : "启用此层");
                enabled.Width = 26;
                Control arrow = expandable ? Arrow(open, () => {
                    if (!_expanded.Add(d.Id)) _expanded.Remove(d.Id);
                    RefreshStack();
                }, hasIssue: _issueNodes.Contains(d.Id)) : new Border { Width = 28 };
                var modifiers = KeyModifiers.None;
                var icon = Missing(d)
                    ? MakeIcon(FluentGlyph.Warning, 15, secondary: !d.IsEnabled)
                    : CreateSourceIcon(d.SourceId, 15, secondary: !d.IsEnabled);
                var name = ActionRow(icon, Describe(d),
                    () => SelectNode(d.Id, modifiers), secondary: !d.IsEnabled);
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
                bool isGraphicSummary = false;
                if (desc?.Preview is { } draw) {
                    summary = _previousPreviews.GetValueOrDefault(d.Id) is DriverRowPreview previous && previous.CanReuse(d)
                        ? previous
                        : new DriverRowPreview(draw, d, output.Foreground ?? Brushes.Gray) { Width = 76, Height = 20, ClipToBounds = true };
                    isGraphicSummary = true;
                } else if (desc?.Summary is { } describe) {
                    summary = Label(describe(d), secondary: true);
                } else if (desc?.TransparentStack == null && unitsKind == DriverValueKind.Vector2) {
                    summary = _previousPreviews.GetValueOrDefault(d.Id) as DriverSparkline ??
                        new DriverSparkline { Width = 76, Height = 26 };
                    isGraphicSummary = true;
                }
                if (summary != null) {
                    summary.MaxWidth = 90;
                    summary.IsHitTestVisible = false;
                    _summaries[d.Id] = summary;
                    if (isGraphicSummary)
                        line.SizeChanged += (_, e) => summary.IsVisible = e.NewSize.Width >= 365;
                }
                Cell(summary ?? new Border());
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0 };
                Button Tool(FluentGlyph glyph, Action command, string title) {
                    var tool = ToolIcon(glyph, command, title);
                    tool.Width = 26;
                    buttons.Children.Add(tool);
                    return tool;
                }
                if (into is { } childBranch) {
                    Tool(FluentGlyph.Add, () => ShowStackPicker(childBranch), "添加子操作");
                    Tool(FluentGlyph.Open, () => FocusBranch(childBranch), "聚焦子树");
                }
                Button? moreBtn = null;
                moreBtn = Tool(FluentGlyph.MoreHorizontal, () => TreeMenu(d.Id, false, moreBtn), "更多操作");
                var right = new Grid { Width = unitsKind == DriverValueKind.Vector2 ? 110 : 82, Children = { output, buttons } };
                output.HorizontalAlignment = HorizontalAlignment.Right;
                buttons.HorizontalAlignment = HorizontalAlignment.Right;
                Cell(right);
                if (_overridden.TryGetValue(d.Id, out var by)) {
                    name.Opacity = .62;
                    if (name.Content is Grid contentGrid && contentGrid.Children.Count > 1 && contentGrid.Children[1] is TextBlock labelText)
                        labelText.TextDecorations = TextDecorations.Strikethrough;
                    ToolTip.SetTip(name, $"已被「{by}」覆盖");
                }
                void Hover(bool active) {
                    grip.Opacity = active ? 1 : 0.22;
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
                var rowView = AddRow(line, level, d.Id, branch, into, _selection.Contains(d.Id));
                if (into is { } dropBranch)
                    ListenForBranchDrop(rowView, dropBranch, rowView);
                if (!open) continue;
                foreach (var s in stacks) {
                    var address = new Branch(d.Id, s.Id);
                    if (stacks.Length == 1) {
                        RenderList(address, level + 1);
                        if (d.Stack(s.Id).Count == 0) {
                            var empty = Label("暂无内容", secondary: true);
                            empty.FontSize = 12;
                            empty.Opacity = 0.65;
                            empty.Margin = new Thickness(12, 4, 8, 4);
                            empty.IsHitTestVisible = false;
                            AddRow(empty, level + 1, Guid.Empty, address, address, false);
                        }
                    } else RenderBranch(address, s.Label, level + 1);
                }
                foreach (var p in parameters) RenderBranch(new(d.Id, p.Id), p.Label, level + 1);
            }
        }
        void RenderBranch(Branch b, string title, int level) {
            bool open = !_collapsed.Contains(b);
            var toggle = Arrow(open, () => { if (!_collapsed.Add(b)) _collapsed.Remove(b); RefreshStack(); },
                hasIssue: _issueBranches.Contains(b));
            var label = ActionRow(ParamOf(b) == null ? FluentGlyph.Layer : FluentGlyph.MathFormula, title, () => SelectBranch(b), secondary: true);
            var result = Label("", secondary: true);
            result.MaxWidth = 146;
            _outputs.Add((b.Owner, result, b.Key, Units(b)));
            var add = ToolIcon(FluentGlyph.Add, () => ShowStackPicker(b), "添加到 " + title);
            add.IsEnabled = Room(b, Layers(b).Count + 1) && Nesting(b) < DriverTree.MaxDepth;
            var line = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Left);
            line.Children.Add(toggle);
            line.Children.Add(Row(label, result, add, ToolIcon(FluentGlyph.Open, () => FocusBranch(b), "聚焦子树")));
            var rowView = AddRow(line, level, Guid.Empty, b, b, _selectedBranch == b);
            ListenForBranchDrop(rowView, b, rowView);
            if (open) RenderList(b, level + 1);
        }
    }

    void RenderInspector(DriverStackWindow window, DriverSlot slot) {
        var panel = window.Inspector.Children;
        if (_selectedBranch is { } b) {
            panel.Add(Row(Label(BranchLabel(b), heading: true), ActionButton("聚焦", () => FocusBranch(b))));
            if (ParamOf(b) is { ShowInInspector: true } p && p.Visible?.Invoke(At(b.Owner)) != false) {
                panel.Add(Label(p.Active?.Invoke(At(b.Owner)) == false ? "基础值（驱动未生效）" : "基础值（驱动仍生效）", secondary: true));
                panel.Add(Parameters(slot, At(b.Owner), p));
            }
            panel.Add(ActionRow(FluentGlyph.Add, "添加操作", () => ShowStackPicker(b)));
            return;
        }
        if (_selection.Count == 0) {
            panel.Add(Label("参数", heading: true));
            panel.Add(Label("点选编辑 · Ctrl 多选 · Shift 连选", secondary: true));
            return;
        }
        if (_selection.Count == 1) {
            var id = _selection.Single();
            var loc = _locations[id];
            var d = At(id);
            var desc = Descriptor(d);
            var title = ActionRow(Missing(d) ? MakeIcon(FluentGlyph.Warning, 15) : CreateSourceIcon(d.SourceId, 15),
                Describe(d), () => Rename(id), tip: "重命名 (F2)");
            title.FontWeight = FontWeight.SemiBold;
            int header = 0;
            Button? headerMore = null;
            headerMore = ToolIcon(FluentGlyph.MoreHorizontal, () => TreeMenu(id, false, headerMore), "操作菜单");
            panel.Insert(header++, Row(title, Pill(TypeBadge(d, loc)), headerMore));
            if (d.Name != null) panel.Insert(header++, Label(OperationLabel(d), secondary: true));
            if (Missing(d)) panel.Insert(header++, Label("找不到对应操作或变量", secondary: true));
            if (_overridden.TryGetValue(id, out var by))
                panel.Insert(header, Label($"已被「{by}」覆盖", secondary: true));
            if (desc != null) RenderParameters(window, slot, d);
            if (desc is { Stacks.Length: > 1 }) {
                foreach (var child in desc.Stacks) {
                    var address = new Branch(id, child.Id);
                    var result = Label("", secondary: true);
                    result.MaxWidth = 180;
                    _outputs.Add((id, result, child.Id, Units(address)));
                    var line = Row(ActionRow(FluentGlyph.Layer, child.Label, () => SelectBranch(address)),
                        result, ToolIcon(FluentGlyph.Open, () => FocusBranch(address), $"聚焦{child.Label}"));
                    var host = new Border { CornerRadius = new CornerRadius(5), Child = line };
                    ListenForBranchDrop(host, address, host);
                    panel.Add(host);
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
        if (!Continuous(out _, out _, out _)) panel.Add(Label("需在同一层内连选才能编组或包裹", secondary: true));
        foreach (var (parent, s) in Wrappers()) {
            var text = WrapLabel(parent, s);
            actions.Children.Add(ActionRow(FluentGlyph.Layer, text, () => Wrap(parent, s)));
        }
        panel.Add(actions);
    }

    void AttachMove(Border grip, Guid id) {
        var window = _stack!;
        var slot = _stackSlot!;
        (Branch Branch, int Index)? destination = null;
        Border? sourceRow = null;
        IPointer? activePointer = null;
        Point origin = default;
        bool dragging = false;
        bool mismatch = false;
        void ClearOverlay() => window.DropOverlay.Children.Clear();
        void ShowStatus(string text, string brushKey) {
            window.DragStatusText.Text = text;
            window.DragStatus.Bind(Border.BorderBrushProperty, window.DragStatus.GetResourceObservable(brushKey));
            window.DragStatus.IsVisible = true;
        }
        void Reset() {
            ClearOverlay();
            window.DragStatus.IsVisible = false;
            if (sourceRow != null) {
                sourceRow.Opacity = 1;
                sourceRow = null;
            }
            if (_cancelDrag != null && activePointer == null)
                _cancelDrag = null;
            destination = null;
            dragging = false;
        }
        void Cancel() {
            var ptr = activePointer;
            activePointer = null;
            _cancelDrag = null;
            if (ptr?.Captured == grip) ptr.Capture(null);
            Reset();
        }
        void ShowDropIndicator(TreeRow? row, bool into, double lineY, int level, bool canMove, bool mismatch) {
            ClearOverlay();
            var brushKey = !canMove ? "SystemFillColorCriticalBrush"
                : mismatch ? "SystemFillColorCautionBrush"
                : "AccentFillColorDefaultBrush";
            if (into && row != null) {
                var bounds = row.View.Bounds;
                var tint = new Border {
                    CornerRadius = new CornerRadius(4),
                    Opacity = 0.12
                };
                tint.Bind(Border.BackgroundProperty, tint.GetResourceObservable(brushKey));
                var frame = new Border {
                    Width = Math.Max(0, bounds.Width),
                    Height = Math.Max(0, bounds.Height),
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(2),
                    Child = tint
                };
                frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable(brushKey));
                Canvas.SetLeft(frame, bounds.Left);
                Canvas.SetTop(frame, bounds.Top);
                window.DropOverlay.Children.Add(frame);
                return;
            }
            double indentX = level * 18;
            double barWidth = Math.Max(24, window.Layers.Bounds.Width - indentX - 3);
            var bar = new Border {
                Width = barWidth,
                Height = 2,
                CornerRadius = new CornerRadius(1)
            };
            bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable(brushKey));
            Canvas.SetLeft(bar, indentX + 3);
            Canvas.SetTop(bar, lineY - 1);
            var dot = new Avalonia.Controls.Shapes.Ellipse {
                Width = 6,
                Height = 6
            };
            dot.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, dot.GetResourceObservable(brushKey));
            Canvas.SetLeft(dot, indentX);
            Canvas.SetTop(dot, lineY - 3);
            window.DropOverlay.Children.Add(bar);
            window.DropOverlay.Children.Add(dot);
        }
        grip.PointerPressed += (_, e) => {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            origin = e.GetPosition(window.Layers);
            e.Pointer.Capture(grip);
            if (e.Pointer.Captured == grip) {
                activePointer = e.Pointer;
                _cancelDrag = Cancel;
            }
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) => {
            if (e.Pointer.Captured != grip) return;
            var point = e.GetPosition(window.Layers);
            if (!dragging && Math.Abs(point.Y - origin.Y) + Math.Abs(point.X - origin.X) < 5) return;
            if (!dragging) {
                dragging = true;
                sourceRow = _rows.FirstOrDefault(r => r.Id == id)?.View;
                if (sourceRow != null) sourceRow.Opacity = 0.4;
            }
            var viewport = window.Viewport;
            var y = e.GetPosition(viewport).Y;
            if (y < 18 || y > viewport.Bounds.Height - 18)
                viewport.Offset = new Vector(viewport.Offset.X, Math.Max(0, viewport.Offset.Y + (y < 18 ? -14 : 14)));
            var row = _rows.FirstOrDefault(r => point.Y <= r.View.Bounds.Bottom);
            Branch branch = _focus;
            int index = Layers(branch).Count;
            int level = 0;
            bool intoMode = false;
            double lineY = (_rows.LastOrDefault()?.View.Bounds.Bottom ?? 0) + 1;
            if (row != null) {
                var bounds = row.View.Bounds;
                var ratio = bounds.Height > 0 ? (point.Y - bounds.Top) / bounds.Height : 0.5;
                if (row.Into is { } into && (row.Id == Guid.Empty || ratio is > .23 and < .77)) {
                    branch = into;
                    index = Layers(branch).Count;
                    intoMode = true;
                } else if (row.Id != Guid.Empty) {
                    bool after = ratio > .5;
                    branch = row.Parent;
                    level = row.Level;
                    index = _locations[row.Id].Index + (after ? 1 : 0);
                    lineY = after ? bounds.Bottom + 1 : bounds.Top - 1;
                }
            }
            bool canMove = CanMove(id, branch);
            var sourceLoc = _locations[id];
            bool noOp = canMove && sourceLoc.Parent == branch && (index == sourceLoc.Index || index == sourceLoc.Index + 1);
            if (!canMove) {
                destination = null;
                ShowDropIndicator(row, intoMode, lineY, level, canMove: false, mismatch: false);
                ShowStatus("无法放到这里", "SystemFillColorCriticalBrush");
                return;
            }
            if (noOp) {
                destination = null;
                ClearOverlay();
                window.DragStatus.IsVisible = false;
                return;
            }
            if (destination != (branch, index)) mismatch = TypeMismatch(slot, sourceLoc, branch, index);
            ShowDropIndicator(row, intoMode, lineY, level, canMove: true, mismatch: mismatch);
            if (destination == (branch, index)) return;
            destination = (branch, index);
            if (mismatch)
                ShowStatus("类型不匹配", "SystemFillColorCautionBrush");
            else
                window.DragStatus.IsVisible = false;
        };
        grip.PointerCaptureLost += (_, _) => {
            activePointer = null;
            _cancelDrag = null;
            Reset();
        };
        grip.PointerReleased += (_, e) => {
            if (e.Pointer.Captured != grip) return;
            var target = destination;
            activePointer = null;
            _cancelDrag = null;
            e.Pointer.Capture(null);
            if (target is { } at) Move(id, at.Branch, at.Index);
            e.Handled = true;
        };
    }

    void CopySelection() {
        _clipboard = DriverTree.Copy(SelectedRoots(), _surface.Registry);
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
