using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.Editor;

public partial class ModifierStack : UserControl, IDisposable {
    readonly ScrollViewer _scroll = null!;
    readonly List<(PluginRegistration Entry, Button Button, TextBlock Reason, TextBlock Group)> _catalog = [];
    readonly List<TextBlock> _catalogHeaders = [];
    readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    bool _initialized;
    IPointer? _pointer;
    ModifierCard? _dragged;
    Point _origin, _cursor;
    bool _dragging;
    bool _hasDrop;
    int _destination;

    internal EditorWorkspace Workspace { get; } = null!;
    internal PluginRegistry Registry { get; } = null!;
    internal IReadOnlyList<Element> Selection { get; } = null!;
    internal Element Element => Selection[0];

    public ModifierStack() => InitializeComponent();

    internal ModifierStack(EditorWorkspace workspace, PluginRegistry registry, IReadOnlyList<Element> selection,
        ScrollViewer scroll) : this() {
        Workspace = workspace;
        Registry = registry;
        Selection = selection;
        _scroll = scroll;
        _autoScroll.Tick += OnAutoScroll;
        AddHandler(KeyDownEvent, OnDragKey, RoutingStrategies.Tunnel);
        AddButton.GotFocus += (_, _) => workspace.Focus(null);
    }

    internal void Refresh() {
        ClearDrag();
        var models = Element.Modifiers;
        var cards = Cards.Children;
        for (int i = cards.Count - 1; i >= 0; i--) {
            var card = (ModifierCard)cards[i];
            if (card.Model.Owner != Element) {
                card.Dispose();
                cards.RemoveAt(i);
            }
        }
        // Move existing controls in place. Removing and reattaching them would commit
        // or discard pending input on focus loss, even for a simple reorder.
        for (int i = 0; i < models.Count; i++) {
            int index = i;
            while (index < cards.Count && ((ModifierCard)cards[index]).Model != models[i])
                index++;
            if (index == cards.Count)
                cards.Insert(i, new ModifierCard(this, models[i], expanded: _initialized || models.Count == 1));
            else if (index != i)
                cards.Move(index, i);
            ((ModifierCard)cards[i]).Refresh();
        }
        EmptyHint.IsVisible = models.Count == 0;
        Cards.IsVisible = models.Count != 0;
        _initialized = true;
        if (AddButton.Flyout!.IsOpen)
            RefreshCatalog();
    }

    void OnCatalogOpening(object? sender, EventArgs e) {
        if (CatalogList.Children.Count == 0) {
            var entries = Registry.Registrations.Where(entry => entry.ModifierCatalog != null);
            foreach (var group in entries.GroupBy(entry => entry.ModifierCatalog!.Category)) {
                var header = new TextBlock { Text = group.Key, FontSize = 12, Opacity = 0.7, Margin = new Thickness(2, 4, 0, 0) };
                _catalogHeaders.Add(header);
                CatalogList.Children.Add(header);
                foreach (var entry in group)
                    AddCatalogItem(entry, header);
            }
            if (_catalog.Count == 0)
                CatalogList.Children.Add(new TextBlock { Text = "暂无可添加的修饰器", FontSize = 12, Opacity = 0.75 });
        }
        CatalogSearch.Clear();
        RefreshCatalog();
        Dispatcher.UIThread.Post(() => CatalogSearch.Focus());
    }

    void OnCatalogSearchChanged(object? sender, TextChangedEventArgs e) => FilterCatalog();

    void AddCatalogItem(PluginRegistration entry, TextBlock groupHeader) {
        var catalog = entry.ModifierCatalog!;
        var icon = catalog.IconFactory?.Invoke() ?? new FluentIcon { Icon = Icon.Layer, FontSize = 16 };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*"), ColumnSpacing = 8 };
        var name = new TextBlock { Text = catalog.Name, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(name, 1);
        row.Children.Add(new Decorator { Width = 16, Height = 16, Child = icon });
        row.Children.Add(name);
        var button = new Button {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        button.Click += (_, _) => {
            AddButton.Flyout!.Hide();
            Insert(entry, Element.Modifiers.Count);
        };
        var reason = new TextBlock { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        CatalogList.Children.Add(button);
        CatalogList.Children.Add(reason);
        _catalog.Add((entry, button, reason, groupHeader));
    }

    void RefreshCatalog() {
        foreach (var (entry, button, reason, _) in _catalog) {
            var issue = Registry.ModifierIssue(Element, entry);
            button.IsEnabled = issue == null;
            reason.Text = issue;
        }
        FilterCatalog();
    }

    void FilterCatalog() {
        string query = CatalogSearch.Text?.Trim() ?? string.Empty;
        foreach (var header in _catalogHeaders) header.IsVisible = false;
        bool any = false;
        foreach (var (entry, button, reason, group) in _catalog) {
            var catalog = entry.ModifierCatalog!;
            bool match = query.Length == 0
                || catalog.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || catalog.Category.Contains(query, StringComparison.OrdinalIgnoreCase);
            button.IsVisible = match;
            reason.IsVisible = match && !string.IsNullOrEmpty(reason.Text);
            if (match) {
                group.IsVisible = true;
                any = true;
            }
        }
        CatalogEmpty.IsVisible = _catalog.Count > 0 && !any;
    }

    internal void Insert(PluginRegistration entry, int index, Modifier? source = null) {
        if (Registry.ModifierIssue(Element, entry) != null)
            return;
        var model = source == null ? entry.Create<Modifier>() : Registry.Duplicate(source);
        Workspace.EditStructure(() => Element.Modifiers.Insert(index, model));
        Reveal(index);
    }

    internal void Move(int from, int to) {
        if (to < 0 || to >= Element.Modifiers.Count || from == to)
            return;
        Workspace.EditStructure(() => Element.Modifiers.Move(from, to));
        Reveal(to);
    }

    void Reveal(int index) {
        var card = (ModifierCard)Cards.Children[index];
        Dispatcher.UIThread.Post(() => card.Reveal(_scroll.Viewport.Height), DispatcherPriority.Loaded);
    }

    internal void BeginDrag(ModifierCard card, PointerPressedEventArgs e) {
        if (_pointer != null || Cards.Children.Count < 2 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (!card.IsKeyboardFocusWithin)
            card.Heading.Child!.Focus();
        _origin = e.GetPosition(_scroll);
        _pointer = e.Pointer;
        _dragged = card;
        e.Pointer.Capture(this);
        if (e.Pointer.Captured != this)
            ClearDrag();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer)
            return;
        _cursor = e.GetPosition(_scroll);
        if (!_dragging && Point.Distance(_cursor, _origin) < 4)
            return;
        if (!_dragging) {
            _dragging = true;
            if (_dragged != null) _dragged.Opacity = 0.4;
        }
        UpdateDrop();
        if (ScrollStep() != 0)
            _autoScroll.Start();
        else
            _autoScroll.Stop();
        e.Handled = true;
    }

    int ScrollStep() {
        if (!new Rect(_scroll.Bounds.Size).Contains(_cursor))
            return 0;
        if (_cursor.Y < 24)
            return -12;
        return _cursor.Y > _scroll.Bounds.Height - 24 ? 12 : 0;
    }

    void OnAutoScroll(object? sender, EventArgs e) {
        var offset = _scroll.Offset;
        _scroll.Offset = offset + new Vector(0, ScrollStep());
        if (_scroll.Offset == offset)
            _autoScroll.Stop();
        UpdateDrop();
    }

    void UpdateDrop() {
        DropOverlay.Children.Clear();
        _hasDrop = false;
        if (_dragged == null || !new Rect(_scroll.Bounds.Size).Contains(_cursor) || _scroll.TranslatePoint(_cursor, Cards) is not { } point ||
            point.X < 0 || point.X > Cards.Bounds.Width || point.Y < -8 || point.Y > Cards.Bounds.Height + 8)
            return;
        var cards = Cards.Children;
        int boundary = 0;
        while (boundary < cards.Count && point.Y > cards[boundary].Bounds.Center.Y)
            boundary++;
        int source = cards.IndexOf(_dragged);
        // The insertion boundary is measured before removing the source.
        _destination = boundary > source ? boundary - 1 : boundary;
        if (_destination == source)
            return;
        double lineY = boundary == 0 ? cards[0].Bounds.Top - 4
            : boundary == cards.Count ? cards[^1].Bounds.Bottom + 4
            : (cards[boundary - 1].Bounds.Bottom + cards[boundary].Bounds.Top) / 2;
        double barWidth = Math.Max(24, Cards.Bounds.Width - 3);
        var bar = new Border {
            Width = barWidth,
            Height = 2,
            CornerRadius = new CornerRadius(1)
        };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("AccentFillColorDefaultBrush"));
        Canvas.SetLeft(bar, 3);
        Canvas.SetTop(bar, lineY - 1);
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 6, Height = 6 };
        dot.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, dot.GetResourceObservable("AccentFillColorDefaultBrush"));
        Canvas.SetLeft(dot, 0);
        Canvas.SetTop(dot, lineY - 3);
        DropOverlay.Children.Add(bar);
        DropOverlay.Children.Add(dot);
        _hasDrop = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        if (_dragging) {
            _cursor = e.GetPosition(_scroll);
            UpdateDrop();
        }
        int source = Cards.Children.IndexOf(_dragged!);
        int destination = _hasDrop ? _destination : -1;
        ClearDrag();
        Move(source, destination);
        e.Handled = true;
    }

    void OnDragKey(object? sender, KeyEventArgs e) {
        if (_pointer != null && e.Key == Key.Escape) {
            ClearDrag();
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer && e.Pointer.Captured != this)
            ClearDrag();
    }

    void ClearDrag() {
        _autoScroll.Stop();
        var pointer = _pointer;
        _pointer = null;
        if (_dragged != null) _dragged.Opacity = 1;
        _dragged = null;
        _dragging = false;
        _hasDrop = false;
        DropOverlay.Children.Clear();
        if (pointer?.Captured == this)
            pointer.Capture(null);
    }

    public void Dispose() {
        ClearDrag();
        AddButton.Flyout?.Hide();
        foreach (ModifierCard card in Cards.Children)
            card.Dispose();
    }
}
