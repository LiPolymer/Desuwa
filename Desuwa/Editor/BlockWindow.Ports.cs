using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed partial class BlockWindow {
    sealed record Jack(SceneBlock Block, DriverSlot Slot, bool Output) {
        internal BlockPort Key => new(Block.Id, Output ? "" : Slot.Id);
    }
    sealed record Cable(BlockPort From, BlockPort To, DriverValueKind Kind);
    readonly Dictionary<BlockPort, Border> _ports = [];
    readonly List<Cable> _edges = [];
    readonly HashSet<BlockId> _related = [];
    static readonly Cursor Cross = new(StandardCursorType.Cross);
    Jack? _cable;
    Point _end;

    static IBrush ColorOf(DriverValueKind kind) => kind switch {
        DriverValueKind.Number => Brushes.DodgerBlue, DriverValueKind.Bool => Brushes.MediumSeaGreen,
        DriverValueKind.Vector2 => Brushes.MediumPurple, DriverValueKind.Color => Brushes.DeepPink,
        DriverValueKind.Resource => Brushes.DarkOrange, _ => Brushes.Teal
    };

    void CollectCables() {
        _edges.Clear();
        foreach (var b in _blocks.Values) foreach (var input in b.Inputs) {
            var stack = b.Model is Driver d ? d.Stack(input.Id) : b.Model.Drivers.Get(input.Id);
            foreach (var op in stack) {
                if (op.VariableId is not Guid id) continue;
                var kind = (op as VariableDriver)?.PortKind ?? _blocks.GetValueOrDefault(new(id))?.Output ?? input.Kind;
                _edges.Add(new(new(new(id), ""), new(b.Id, input.Id), kind));
            }
        }
    }
    void Trace(BlockId? selected) {
        _related.Clear();
        if (selected is { } id) {
            _related.Add(id);
            if (_nodes.TryGetValue(id, out var node)) foreach (var output in node.Outputs) _related.Add(new(output.Id));
            foreach (var block in _blocks.Values)
                if (block.Element?.Id == id.Owner || block.Parent == id) _related.Add(block.Id);
            foreach (bool upstream in new[] { true, false }) {
                bool more;
                do {
                    more = false;
                    foreach (var link in _edges) {
                        var from = upstream ? link.To.Block : link.From.Block;
                        var to = upstream ? link.From.Block : link.To.Block;
                        if (_related.Contains(from)) more |= _related.Add(to);
                    }
                } while (more);
            }
        }
        _cables.InvalidateVisual();
    }

    Border Port(Jack jack) {
        var tint = ColorOf(jack.Slot.Kind);
        var pip = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = tint,
            Width = 12, Height = 12, Background = jack.Output || BlockEdits.Incoming(jack.Block, jack.Slot.Id) != null ? tint : Brushes.Transparent };
        var host = new Border { Width = 24, Height = 26, Child = pip, Background = Brushes.Transparent, Tag = jack,
            Cursor = Cross };
        var caption = $"{NameOf(jack.Block)} · {jack.Slot.Label} · {DriverMath.KindLabel(jack.Slot.Kind)}";
        ToolTip.SetTip(host, caption + (jack.Output ? " · 输出" : " · 输入，右键断开"));
        Avalonia.Automation.AutomationProperties.SetName(host, caption + (jack.Output ? " 输出" : " 输入"));
        if (!jack.Output && jack.Block.Element?.IsEffectivelyLocked() != true && BlockEdits.Incoming(jack.Block, jack.Slot.Id) != null) {
            var disconnect = new MenuItem { Header = "断开输入" };
            disconnect.Click += (_, _) => Commit(() => BlockEdits.Disconnect(jack.Block, jack.Slot.Id));
            host.ContextMenu = new ContextMenu { Items = { disconnect } };
        }
        _ports[jack.Key] = host;
        return host;
    }

    void Fields(StackPanel body, SceneBlock block) {
        foreach (var slot in block.Inputs) {
            var stack = block.Model is Driver d ? d.Stack(slot.Id) : block.Model.Drivers.Get(slot.Id);
            if (slot.Active?.Invoke(block.Model) == false && stack.Count == 0) continue;
            var label = Label(slot.Label);
            var incoming = BlockEdits.Incoming(block, slot.Id);
            var source = incoming?.VariableId is Guid id ? _blocks.GetValueOrDefault(new(id)) : null;
            var info = Label(incoming != null ? source != null ? NameOf(source) : "已失效" :
                stack.Count > 0 ? $"{stack.Count} 层" : DriverMath.KindLabel(slot.Kind));
            info.MaxWidth = 80;
            info.Opacity = .7;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 4,
                Children = { Port(new(block, _edits.Inlet(block, slot), false)), label, info } };
            Grid.SetColumn(label, 1); Grid.SetColumn(info, 2);
            if (block.Element == null || _workspace.ActiveLayer.Contains(block.Element)) {
                var fx = Command("fx", () => OpenPanel(block, slot));
                fx.Classes.Add("tool");
                ToolTip.SetTip(fx, "编辑驱动栈");
                Grid.SetColumn(fx, 3);
                row.Children.Add(fx);
            }
            if (block.Model is SceneVariable) {
                var output = Port(new(block, slot, true));
                Grid.SetColumn(output, 4);
                row.Children.Add(output);
            }
            body.Children.Add(row);
            for (int i = 0; i < stack.Count; i++) {
                var operation = stack[i];
                if (operation is VariableDriver) continue;
                var step = _blocks[new(operation.Id)];
                var title = Label($"{i + 1}   {NameOf(step)}");
                title.Margin = new Thickness(24, 2, 4, 2);
                title.Opacity = .8;
                int through = i;
                var extract = new MenuItem { Header = "提取到此步为共享信号" };
                extract.Click += (_, _) => Commit(() => _edits.Extract(block, slot, through, NewPoint()));
                title.ContextMenu = new ContextMenu { Items = { extract } };
                ToolTip.SetTip(title, "右键提取为共享信号");
                body.Children.Add(title);
                if (step.Inputs.Count > 0) Fields(body, step);
            }
        }
    }

    BlockId? OwnerOf(BlockId key) => _groups.TryGetValue(key, out var id) ? id : _blocks.GetValueOrDefault(key)?.Parent;
    bool Inside(BlockId key, BlockId owner) {
        for (BlockId? p = key; p != null; p = OwnerOf(p.Value)) if (p == owner) return true;
        return false;
    }
    void BoundaryPorts(BlockId key, StackPanel panel) {
        if (_blocks.GetValueOrDefault(key)?.Model is SceneVariable output) {
            var pin = Port(new(_blocks[key], output.CreateSlot(), true));
            pin.HorizontalAlignment = HorizontalAlignment.Right;
            panel.Children.Add(pin);
        }
        foreach (var edge in _edges) {
            bool a = Inside(edge.From.Block, key), b = Inside(edge.To.Block, key);
            if (a == b) continue;
            var address = a ? edge.From : edge.To;
            if (_ports.ContainsKey(address) || !_blocks.TryGetValue(address.Block, out var model)) continue;
            var slot = model.Inputs.FirstOrDefault(s => a || s.Id == address.Field);
            if (slot == null) continue;
            var pin = Port(new(model, a ? slot : _edits.Inlet(model, slot), a));
            DockPanel.SetDock(pin, a ? Dock.Right : Dock.Left);
            panel.Children.Add(new DockPanel { Children = { pin, Label(a ? NameOf(model) : $"{NameOf(model)} · {slot.Label}") } });
        }
    }

    BlockPosition NewPoint() {
        var start = ToWorld(new Point(18, 18));
        var rect = new Rect(start, new Size(260, 140));
        foreach (var c in _cards.Values.Where(c => c.Parent == _world).OrderBy(c => c.Bounds.Top))
            if (rect.Intersects(c.Bounds)) rect = rect.WithY(c.Bounds.Bottom + 18);
        if (rect.Top > ToWorld(new Point(0, _viewport.Bounds.Height)).Y - 60) {
            _offset = new Vector(_offset.X, 30 - rect.Top * _zoom);
            UpdateMatrix();
        }
        return new(rect.X, rect.Y);
    }

    IEnumerable<DriverRegistration> Sources(DriverSlot? slot) => Registry.Drivers.Values.Where(r =>
        !string.IsNullOrEmpty(r.Label) && (slot == null || r.OutputKind == slot.Kind &&
        (slot.Kind != DriverValueKind.Resource || r.OutputConstraint != null && slot.Constraint?.AcceptsOutput(r.OutputConstraint) != ResourceCompatibility.Incompatible)))
        .OrderBy(r => r.Label);

    void CreateSignal(DriverRegistration entry, BlockPosition position, Jack? target) {
        var output = SignalRegistration.CreateOutput(entry, entry.Label);
        Guid? host = entry.Scope == DriverSourceScope.Host ? target?.Block.Element?.Id ?? _workspace.Selection.FirstOrDefault()?.Id : null;
        var node = new SignalNode(Guid.NewGuid(), entry.Label, [output], host);
        _edits.AddNode(node, position);
        if (target != null) _edits.Connect(output, target.Block, target.Slot.Id);
    }

    Point Center(Control port) => port.TranslatePoint(new Rect(port.Bounds.Size).Center, _viewport) ?? default;
    Jack? At(Point point) {
        foreach (var port in _ports.Values)
            if (((Vector)(Center(port) - point)).Length <= Math.Max(10, _zoom * 12)) return (Jack)port.Tag!;
        return null;
    }
    string? Reason(Jack a, Jack b) {
        if (a.Output == b.Output) return "请将输出接到输入";
        var target = a.Output ? b : a;
        return _edits.ConnectionIssue((SceneVariable)(a.Output ? a : b).Block.Model, target.Block, target.Slot);
    }
    void PreviewCable(Point point) {
        var start = _cable!;
        var hit = At(point);
        _end = hit == null ? point : Center(_ports[hit.Key]);
        if (hit != null) {
            var reason = Reason(start, hit);
            _indicator.Receive(new Rect(_end.X - 10, _end.Y - 10, 20, 20), reason == null ? DropVerdict.Allowed : DropVerdict.Rejected);
            var end = start.Output ? hit : start;
            var old = BlockEdits.Incoming(end.Block, end.Slot.Id);
            string previous = old?.VariableId is Guid id && _blocks.TryGetValue(new(id), out var block) ? $"替换「{NameOf(block)}」 → " : "连接 → ";
            _status.Text = reason ?? $"{previous}{NameOf(end.Block)} · {end.Slot.Label}";
        } else {
            _indicator.Clear();
            _status.Text = "拖到端口连接，松在空白处搜索兼容项";
        }
        _cables.InvalidateVisual();
    }
    void DropCable(Point point) {
        var start = _cable!;
        var hit = At(point);
        Cancel();
        if (!new Rect(_viewport.Bounds.Size).Contains(point)) return;
        if (hit == start) { Selected(start.Block.Id); return; }
        if (hit == null) {
            if (!_cards.Any(pair => pair.Value.TranslatePoint(default, _world) is { } pos && new Rect(pos, pair.Value.Bounds.Size).Contains(ToWorld(point))))
                Search(start, point);
            return;
        }
        if (Reason(start, hit) is { } error) { _status.Text = error; return; }
        var output = (SceneVariable)(start.Output ? start : hit).Block.Model;
        var target = start.Output ? hit : start;
        Commit(() => _edits.Connect(output, target.Block, target.Slot.Id));
    }

    void Search(Jack origin, Point point) {
        var query = new TextBox { PlaceholderText = "搜索兼容项" };
        var list = new StackPanel { Spacing = 3 };
        var popup = new Flyout { Content = new StackPanel { Width = 260, Spacing = 8, Children = { query,
            new ScrollViewer { MaxHeight = 310, Content = list } } }, Placement = PlacementMode.Pointer };
        List<(string Name, Action Run)> choices = [];
        foreach (var block in _blocks.Values) {
            if (!origin.Output && block.Model is SceneVariable v && _edits.ConnectionIssue(v, origin.Block, origin.Slot) == null)
                choices.Add(($"接入 · {NameOf(block)}", () => _edits.Connect(v, origin.Block, origin.Slot.Id)));
            if (origin.Output) foreach (var slot in block.Inputs) {
                var source = (SceneVariable)origin.Block.Model;
                if (_edits.ConnectionIssue(source, block, slot) != null || slot.Active?.Invoke(block.Model) == false) continue;
                string replace = BlockEdits.Incoming(block, slot.Id) == null ? "" : "替换 · ";
                choices.Add(($"{replace}{block.Element?.Name} · {NameOf(block)} · {slot.Label}", () => _edits.Connect(source, block, slot.Id)));
            }
        }
        var p = ToWorld(point);
        if (!origin.Output) foreach (var entry in Sources(origin.Slot))
            choices.Add(($"新建 · {entry.Label}", () => CreateSignal(entry, new(p.X - 230, p.Y), origin)));
        void Filter() {
            list.Children.Clear();
            foreach (var choice in choices.Where(c => c.Name.Contains(query.Text ?? "", StringComparison.OrdinalIgnoreCase))) {
                var action = Command(choice.Name, () => { popup.Hide(); Commit(choice.Run); });
                action.HorizontalAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(action);
            }
            if (list.Children.Count == 0) list.Children.Add(Label("没有可连接的端口"));
        }
        query.TextChanged += (_, _) => Filter();
        popup.Opened += (_, _) => query.Focus();
        Filter();
        popup.ShowAt(_viewport);
    }

    sealed class CableLayer(BlockWindow window) : Control {
        public override void Render(DrawingContext context) {
            foreach (var link in window._edges) {
                if (!window._ports.TryGetValue(link.From, out var a) || !window._ports.TryGetValue(link.To, out var b)) continue;
                var active = window._related.Count == 0 || window._related.Contains(link.From.Block) && window._related.Contains(link.To.Block);
                using var opacity = context.PushOpacity(active ? .87 : .22);
                Wire(window.Center(a), window.Center(b), ColorOf(link.Kind));
            }
            if (window._cable is { } jack && window._ports.TryGetValue(jack.Key, out var port)) {
                var p = window.Center(port);
                Wire(jack.Output ? p : window._end, jack.Output ? window._end : p, ColorOf(jack.Slot.Kind));
            }
            void Wire(Point start, Point end, IBrush color) {
                var path = new StreamGeometry();
                using (var ctx = path.Open()) {
                    var bend = new Vector(Math.Max(34, Math.Abs(end.X - start.X) * .46), 0);
                    ctx.BeginFigure(start, false);
                    ctx.CubicBezierTo(start + bend, end - bend, end);
                    ctx.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(color, 2), path);
            }
        }
    }
}
