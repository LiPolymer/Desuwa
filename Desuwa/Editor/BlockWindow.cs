using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed partial class BlockWindow : FloatingToolWindow {
    readonly SceneSession _session;
    readonly System.Threading.CancellationTokenSource _lifetime = new();
    readonly EditorWorkspace _workspace;
    readonly InspectorSession _inspector;
    readonly BlockEdits _edits;
    SceneDocument Doc => _session.Document;
    PluginRegistry Registry => _session.Registry;
    readonly Grid _viewport = new() { ClipToBounds = true, Background = Brushes.Transparent, Focusable = true };
    readonly Canvas _world = new() { RenderTransformOrigin = RelativePoint.TopLeft };
    readonly MatrixTransform _matrix = new();
    readonly TextBlock _status = Label("拖动标题拼装 · 空白处拆下 · 滚轮缩放 · 拖动画布平移");
    readonly TextBlock _percent = Label("100%");
    readonly TargetIndicator _indicator = new();
    readonly TextBox _search = new() { Width = 152, PlaceholderText = "查找积木，Enter 定位" };
    readonly Dictionary<BlockId, Border> _cards = [];
    readonly Dictionary<BlockId, TargetIndicator> _selections = [];
    readonly Dictionary<BlockId, Control> _titles = [];
    readonly Dictionary<BlockId, SignalNode> _nodes = [];
    readonly Dictionary<BlockId, BlockId> _groups = [];
    readonly Decorator _side = new() { IsVisible = false };
    readonly CableLayer _cables;
    BlockId? _sideId;
    Dictionary<BlockId, SceneBlock> _blocks = [];
    ILookup<BlockId?, SceneBlock> _children = null!;
    BlockId? _selected;
    Vector _offset = new(24, 24);
    double _zoom = 1;
    bool _closed, _queued;

    internal BlockWindow(SceneSession session, EditorWorkspace workspace, InspectorSession inspector) {
        _session = session;
        _workspace = workspace;
        _inspector = inspector;
        _edits = new(session);
        Heading = "积木与接线";
        Width = 880;
        Height = 670;
        MinWidth = 640;
        MinHeight = 390;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(_search);
        actions.Children.Add(Command("定位选区", FocusSelection));
        actions.Children.Add(Command("适应", Fit));
        actions.Children.Add(Command("−", () => Zoom(new Rect(_viewport.Bounds.Size).Center, .8)));
        actions.Children.Add(_percent);
        actions.Children.Add(Command("＋", () => Zoom(new Rect(_viewport.Bounds.Size).Center, 1.25)));
        HeaderActions = actions;
        _viewport.SizeChanged += (_, _) => _cables?.InvalidateVisual();
        _world.RenderTransform = _matrix;
        _viewport.Children.Add(new Dots(this));
        _viewport.Children.Add(_world);
        _cables = new CableLayer(this) { IsHitTestVisible = false };
        _viewport.Children.Add(_cables);
        _viewport.Children.Add(_indicator);
        var footer = new Border { Padding = new Thickness(14, 8, 28, 8), Child = _status };
        Grid.SetRow(footer, 1);
        Grid.SetColumn(_side, 1);
        Grid.SetColumnSpan(footer, 2);
        Body = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { _viewport, _side, footer } };
        _search.KeyDown += (_, e) => {
            if (e.Key != Key.Enter) return;
            var query = _search.Text?.Trim() ?? "";
            var hits = _blocks.Values.Where(b => NameOf(b).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count > 0) Locate(hits[(hits.FindIndex(b => b.Id == _selected) + 1) % hits.Count].Model);
            else _status.Text = "没有找到匹配的积木";
            e.Handled = true;
        };
        _viewport.PointerWheelChanged += (_, e) => {
            if (_pointer == null) Zoom(e.GetPosition(_viewport), Math.Pow(1.15, e.Delta.Y));
            e.Handled = true;
        };
        _viewport.PointerPressed += Press;
        _viewport.PointerMoved += Move;
        _viewport.PointerReleased += Release;
        _viewport.PointerCaptureLost += (_, _) => Cancel();
        Deactivated += (_, _) => Cancel();
        session.History.Changed += Queue;
        workspace.SelectionChanged += Selection;
        workspace.StructureChanged += Queue;
        Closed += (_, _) => {
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            Cancel();
            session.History.Changed -= Queue;
            workspace.SelectionChanged -= Selection;
            workspace.StructureChanged -= Queue;
            ClosePanel();
        };
        var add = new Button { Content = "添加", Padding = new Thickness(10, 4), Classes = { "accent" } };
        add.Click += (_, _) => AddMenu(add);
        actions.Children.Insert(0, add);
        Rebuild();
        Selection();
    }

    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center,
        FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };

    static Button Command(string title, Action run) {
        var b = new Button { Content = title, Padding = new Thickness(8, 4), MinWidth = 0, FontSize = 12 };
        b.Click += (_, _) => run();
        return b;
    }

    string NameOf(SceneBlock b) => b.Model switch {
        Element e => string.IsNullOrEmpty(e.Name) ? Registry.CatalogFor(e)?.Name ?? b.Registration!.Id : e.Name,
        Modifier m => Registry.ModifierName(m), SceneVariable v => v.Name,
        Driver d => d.Name ?? Registry.FindDriver(d.SourceId)?.Label ?? d.SourceId,
        Arrangement => (b.Registration as ArrangementRegistration)?.ArrangementName ?? "布局",
        Placement => "位置", _ => (b.Registration as OwnedRegistration)?.Label ?? b.Id.Path.TrimStart('/')
    };

    void Queue() {
        if (_closed || _queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => {
            _queued = false;
            if (_closed) return;
            if (_pointer != null) Cancel();
            Rebuild();
        }, DispatcherPriority.Background);
    }

    void ClosePanel() {
        if (_side.Child is BlockDriverPanel panel) panel.Dispose();
        _side.IsVisible = false;
        _side.Child = null;
        _sideId = null;
    }

    void OpenPanel(SceneBlock block, DriverSlot slot) {
        if (_side.Child is BlockDriverPanel existing && _sideId == block.Id) {
            existing.Open(block, slot);
            return;
        }
        ClosePanel();
        var panel = new BlockDriverPanel(_workspace, _workspace.ActiveLayer.Surface, ClosePanel);
        _side.Child = panel;
        _side.IsVisible = true;
        _sideId = block.Id;
        panel.Open(block, slot);
        Dispatcher.UIThread.Post(() => {
            if (!_closed && _sideId == block.Id) Locate(block.Model);
        }, DispatcherPriority.Loaded);
    }

    void Rebuild() {
        _ports.Clear();
        _world.Children.Clear();
        _cards.Clear(); _selections.Clear(); _titles.Clear(); _nodes.Clear(); _groups.Clear();
        var next = SceneBlocks.Project(Doc, Registry, _session.Services.Get<IPrefabResolver>());
        if (_sideId is { } shown && next.GetValueOrDefault(shown)?.Model != _blocks[shown].Model) ClosePanel();
        _blocks = next;
        _children = _blocks.Values.ToLookup(b => b.Parent);
        foreach (var node in Doc.Board.Nodes) {
            var key = new BlockId(node.Id);
            _nodes.Add(key, node);
            foreach (var port in node.Outputs) _groups.Add(new(port.Id), key);
        }
        CollectCables();
        var root = _blocks[new(Doc.Root.Id)];
        double y = 0;
        foreach (var node in Doc.Board.Nodes) {
            var key = new BlockId(node.Id);
            var panel = new StackPanel { Spacing = 4 };
            if (!Collapsed(key)) foreach (var output in node.Outputs) panel.Children.Add(Card(_blocks[new(output.Id)]));
            var group = Frame(key, node.Name, "信号", panel, 266);
            Add(key, group, new(0, y));
            group.Measure(Size.Infinity);
            y = Math.Max(y, Canvas.GetTop(group) + group.DesiredSize.Height + 20);
        }
        foreach (var v in Doc.Variables) {
            var key = new BlockId(v.Id);
            var variableCard = Card(_blocks[key]);
            Add(key, variableCard, new(0, y));
            variableCard.Measure(Size.Infinity);
            y = Math.Max(y, Canvas.GetTop(variableCard) + variableCard.DesiredSize.Height + 20);
        }
        var rootPoint = new Point(320, 0);
        Add(root.Id, Card(root), rootPoint);
        foreach (var loose in Doc.Board.Detached) {
            var block = _blocks[new(BlockSelection.Identity(loose.Model)!.Value)];
            Add(block.Id, Card(block), new(710, 0));
        }
        UpdateMatrix();
        Selected(_selected);
        Dispatcher.UIThread.Post(_cables.InvalidateVisual, DispatcherPriority.Loaded);
    }

    bool Collapsed(BlockId key) => Doc.Board.Layout.TryGetValue(key, out var saved) ? saved.Collapsed :
        _blocks.TryGetValue(key, out var b) && b.Slot is BlockSlot.Layout or BlockSlot.Placement or BlockSlot.Property;

    void Add(BlockId key, Control card, Point fallback) {
        var pos = Doc.Board.Layout.GetValueOrDefault(key, new(fallback.X, fallback.Y));
        Canvas.SetLeft(card, pos.X); Canvas.SetTop(card, pos.Y);
        _world.Children.Add(card);
    }

    Control Card(SceneBlock b) {
        var body = new StackPanel { Spacing = 4 };
        if (!Collapsed(b.Id)) {
            Fields(body, b);
            foreach (var child in _children[b.Id]) {
                if (child.Model is Driver || child.Model is Arrangement layout && b.Model is IContainer c && layout != c.Arrangement ||
                    child.Model is Placement && b.Model is Element e && child.Id.Path != $"@{e.Parent?.Arrangement.Id:D}") continue;
                body.Children.Add(Card(child));
            }
            if (b.Model is Element element) {
                body.Children.Add(Socket(element, false));
                if (b.Model is IContainer) body.Children.Add(Socket(element, true));
            }
        }
        var role = b.Parent == null && b.Removable ? "未挂载" : b.Slot switch {
            BlockSlot.Modifiers => "修饰器", BlockSlot.Variable => _groups.ContainsKey(b.Id) ? "输出" : "变量",
            BlockSlot.Layout => "布局", BlockSlot.Property => "属性", BlockSlot.Placement => "位置",
            _ => b.Model is IContainer ? "容器" : "组件"
        };
        return Frame(b.Id, NameOf(b), role, body, b.Parent == null && !_groups.ContainsKey(b.Id) ? 308 : double.NaN);
    }

    Border Frame(BlockId key, string name, string role, StackPanel body, double width) {
        if (Collapsed(key)) BoundaryPorts(key, body);
        var toggle = Command(Collapsed(key) ? "▸" : "▾", () => {
            var pos = CurrentPosition(key);
            _edits.Edit(() => _edits.Position(key, pos with { Collapsed = !Collapsed(key) }), _workspace.Selection);
        });
        toggle.Classes.Add("tool");
        var title = Label(string.IsNullOrWhiteSpace(name) ? role : name);
        title.FontWeight = FontWeight.SemiBold; title.FontSize = 13;
        var meta = Label(role);
        meta.Opacity = .7;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6,
            Background = Brushes.Transparent, Height = 34, Margin = new Thickness(2, 0, 10, 0), Tag = key,
            Children = { toggle, title, meta } };
        Grid.SetColumn(title, 1); Grid.SetColumn(meta, 2);
        _titles.Add(key, header);
        if (body.Children.Count != 0) body.Margin = new Thickness(10, 2, 8, 8);
        var selection = new TargetIndicator();
        _selections.Add(key, selection);
        var card = new Border { MinWidth = 220, Width = width, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Child = new Grid { Children = { new StackPanel { Children = { header, body } }, selection } } };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        _cards.Add(key, card);
        Menu(header, key);
        return card;
    }

    BlockPosition CurrentPosition(BlockId key) {
        if (Doc.Board.Layout.TryGetValue(key, out var pos)) return pos;
        var card = _cards[key];
        return new(card.Bounds.X, card.Bounds.Y, Collapsed(key));
    }

    void Menu(Control header, BlockId key) {
        var menu = new ContextMenu();
        void Item(string text, Action action) {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (_blocks.TryGetValue(key, out var b) && b.Removable) {
            if (b.Parent == null) Item("返回原位", () => Commit(() => _edits.Restore(b)));
            else Item("拆下", () => Commit(() => _edits.Move(b, null, 0, FreePoint())));
            Item("复制到空白处", () => Commit(() => _edits.Duplicate(b, FreePoint())));
            Item("删除", () => Commit(() => _edits.Delete(b)));
        }
        if (_nodes.TryGetValue(key, out var node)) Item("删除节点和接线", () => Commit(() => _edits.DeleteNode(node)));
        if (menu.Items.Count > 0) header.ContextMenu = menu;
    }

    BlockPosition FreePoint() {
        var p = ToWorld(new Point(_viewport.Bounds.Width * .6, 48));
        return new(p.X, p.Y);
    }

    void Commit(Action change) {
        try {
            var selection = _workspace.Selection.ToArray();
            _workspace.EditStructure(() => _edits.Edit(change, selection));
            if (_workspace.Selection.Any(e => e != Doc.Root && !_workspace.ActiveLayer.Contains(e))) _workspace.Select(null, false);
            Queue();
        } catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Text.Json.JsonException) {
            _status.Text = ex.Message;
        }
    }

    void Selected(BlockId? id) {
        _selected = id;
        foreach (var (key, cue) in _selections) cue.Select(key == id);
        Trace(id);
    }

    void AddMenu(Button anchor) {
        var menu = new ContextMenu();
        var target = _selected is { } key && _blocks.TryGetValue(key, out var selected) ? selected.Element ?? Doc.Root : Doc.Root;
        var parent = target as IContainer ?? target.Parent ?? (IContainer)Doc.Root;
        var elements = new MenuItem { Header = "组件" };
        var modifiers = new MenuItem { Header = $"修饰器 · {target.Name}" };
        foreach (var entry in Registry.ElementCatalog) {
            var item = new MenuItem { Header = entry.Name, IsEnabled = !((Element)parent).IsEffectivelyLocked() };
            item.Click += async (_, _) => {
                try {
                    var element = await entry.CreateAsync(new ElementCreationContext(this, _session.Services, _lifetime.Token));
                    if (element == null || _closed || _blocks.GetValueOrDefault(new(((Element)parent).Id))?.Model != parent) return;
                    if (string.IsNullOrEmpty(element.Name)) element.Name = entry.Name;
                    Commit(() => parent.Children.Add(element));
                } catch (OperationCanceledException) when (_closed) {
                } catch (Exception ex) { _status.Text = ex.Message; }
            };
            elements.Items.Add(item);
        }
        foreach (var entry in Registry.Registrations.OfType<ModifierRegistration>().Where(e => e.Catalog != null)) {
            var item = new MenuItem { Header = entry.Catalog!.Name, IsEnabled = Registry.ModifierIssue(target, entry) == null };
            item.Click += (_, _) => Commit(() => target.Modifiers.Add(entry.Create()));
            modifiers.Items.Add(item);
        }
        menu.Items.Add(elements);
        menu.Items.Add(modifiers);
        var signals = new MenuItem { Header = "独立信号" };
        foreach (var signal in Registry.Signals.Values) {
            var item = new MenuItem { Header = signal.Label };
            item.Click += (_, _) => Commit(() => _edits.AddNode(signal.Create(Registry), NewPoint()));
            signals.Items.Add(item);
        }
        foreach (var entry in Sources(null)) {
            var item = new MenuItem { Header = entry.Label };
            item.Click += (_, _) => Commit(() => CreateSignal(entry, NewPoint(), null));
            signals.Items.Add(item);
        }
        menu.Items.Add(signals);
        menu.Open(anchor);
    }
    void Selection() {
        var element = _workspace.Selection.FirstOrDefault();
        Selected(element != null ? new BlockId(element.Id) : null);
        if (element != null && _pointer == null && _titles.TryGetValue(new(element.Id), out var header) &&
            header.TranslatePoint(default, _viewport) is { } pos && !new Rect(_viewport.Bounds.Size).Contains(pos)) Locate(element);
    }
    void FocusSelection() => Locate(_workspace.Selection.FirstOrDefault() ?? Doc.Root);
    internal void Locate(IDrivable model, string? field = null) {
        var b = _blocks.Values.FirstOrDefault(b => b.Model == model);
        if (b == null) return;
        var id = b.Id;
        while (!_cards.ContainsKey(id) && _blocks.TryGetValue(id, out var current)) {
            if (_groups.TryGetValue(id, out var group)) id = group;
            else if (current.Parent is { } parent) id = parent;
            else return;
        }
        Selected(id);
        if (!_titles.TryGetValue(id, out var title)) return;
        var focus = title.TranslatePoint(default, _world) ?? default;
        _offset = new Vector((_viewport.Bounds.Width - title.Bounds.Width * _zoom) / 2 - focus.X * _zoom, 52 - focus.Y * _zoom);
        UpdateMatrix();
        if (field != null && b.Inputs.FirstOrDefault(i => i.Id == field) is { } slot) {
            OpenPanel(b, slot);
            _status.Text = $"已定位 {NameOf(b)} · {slot.Label}";
        }
    }

    sealed class Dots(BlockWindow window) : Control {
        public override void Render(DrawingContext context) {
            double step = 24 * window._zoom;
            if (step < 12) step *= 2;
            using var opacity = context.PushOpacity(.35);
            for (double x = window._offset.X % step; x < Bounds.Width; x += step)
                for (double y = window._offset.Y % step; y < Bounds.Height; y += step)
                    context.DrawEllipse(Brushes.Gray, null, new Point(x, y), 1, 1);
        }
    }
}
