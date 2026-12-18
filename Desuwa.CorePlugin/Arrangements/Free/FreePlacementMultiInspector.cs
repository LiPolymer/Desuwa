using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using LayoutGrid = Avalonia.Controls.Grid;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementMultiInspector : UserControl, IInspector<IReadOnlyList<FreePlacement>> {
    readonly record struct Item(ElementHost Host, FreePlacement Placement, Rect Rect, Size ParentSize) {
        public void Move(Vector delta) => Placement.ApplyDelta(delta, ParentSize, Rect.Size);
    }

    readonly TextBox _x = new(), _y = new();
    readonly ComboBox _reference = new() {
        ItemsSource = new[] { "选区", "父容器" }, SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly StackPanel _actions = new() { Spacing = 6 };
    readonly UniformGrid _spacing = new() { Columns = 2 };
    readonly TextBlock _hint = new() { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    InspectorContext? _context;
    IReadOnlyList<FreePlacement>? _placements;

    public FreePlacementMultiInspector() {
        var offsets = new LayoutGrid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto"), ColumnSpacing = 8 };
        AddField(offsets, 0, "ΔX", _x);
        AddField(offsets, 2, "ΔY", _y);
        var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        LayoutGrid.SetColumn(unit, 4);
        offsets.Children.Add(unit);

        var align = new UniformGrid { Columns = 3 };
        align.Children.Add(Command("左对齐", AlignmentIcons.HorizontalLeft(), () => Arrange(true, 0)));
        align.Children.Add(Command("水平居中", AlignmentIcons.HorizontalCenter(), () => Arrange(true, 0.5)));
        align.Children.Add(Command("右对齐", AlignmentIcons.HorizontalRight(), () => Arrange(true, 1)));
        align.Children.Add(Command("顶部对齐", AlignmentIcons.VerticalTop(), () => Arrange(false, 0)));
        align.Children.Add(Command("竖直居中", AlignmentIcons.VerticalCenter(), () => Arrange(false, 0.5)));
        align.Children.Add(Command("底部对齐", AlignmentIcons.VerticalBottom(), () => Arrange(false, 1)));
        _spacing.Children.Add(Command("水平等间距", "水平等间距", () => Arrange(true, null)));
        _spacing.Children.Add(Command("竖直等间距", "竖直等间距", () => Arrange(false, null)));
        var reference = new LayoutGrid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        reference.Children.Add(new TextBlock { Text = "对齐基准", VerticalAlignment = VerticalAlignment.Center });
        LayoutGrid.SetColumn(_reference, 1);
        AutomationProperties.SetName(_reference, "对齐基准");
        _reference.SelectionChanged += (_, _) => Refresh();
        reference.Children.Add(_reference);
        _actions.Children.Add(reference);
        _actions.Children.Add(align);
        _actions.Children.Add(_spacing);
        Content = new StackPanel { Spacing = 10, Children = { offsets, _actions, _hint } };
    }

    static Button Command(string name, object content, Action execute) {
        var button = new Button {
            Content = content, Margin = new Thickness(2), MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => execute();
        return button;
    }

    void AddField(LayoutGrid row, int column, string label, TextBox box) {
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        LayoutGrid.SetColumn(caption, column);
        LayoutGrid.SetColumn(box, column + 1);
        AutomationProperties.SetName(box, $"{label}（DIP）");
        box.KeyDown += (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            if (e.Key == Key.Enter)
                Commit(box);
            else
                Refresh();
            box.SelectAll();
        };
        box.LostFocus += (_, _) => Commit(box);
        row.Children.Add(caption);
        row.Children.Add(box);
    }

    public void Mount(IReadOnlyList<FreePlacement> target, InspectorContext context) {
        _placements = target;
        _context = context;
        context.PreviewChanged += Refresh;
        foreach (var element in context.Selection)
            element.PropertyChanged += OnElementChanged;
        Refresh();
    }

    public void Unmount() {
        if (_context is { } context) {
            context.PreviewChanged -= Refresh;
            foreach (var element in context.Selection)
                element.PropertyChanged -= OnElementChanged;
        }
        _context = null;
        _placements = null;
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(Element.IsLocked) or nameof(Element.IsEnabled))
            Refresh();
    }

    // Snapshot all slots before writing any of them. Alignment is in the same
    // parent space as the placement fields, independent of zoom or rotation.
    List<Item> Snapshot() {
        List<Item> result = [];
        if (_context is not { } context || context.Lifetime.IsCancellationRequested ||
            _placements is not { } slots || slots.Count != context.SelectedHosts.Count)
            return result;
        var hosts = context.SelectedHosts;
        for (int i = 0; i < slots.Count; i++) {
            var host = hosts[i];
            if (slots[i].IsFill || !host.IsEffectivelyVisible || host.Parent is not FreeCanvas canvas)
                continue;
            if (host.Context.Element.IsEffectivelyLocked())
                continue;
            result.Add(new Item(host, slots[i], slots[i].ResolveRect(canvas.Bounds.Size, host.Bounds.Size), canvas.Bounds.Size));
        }
        return result;
    }

    void Refresh() {
        if (_context is not { } context)
            return;
        var items = Snapshot();
        _x.IsReadOnly = _y.IsReadOnly = context.IsPreviewing || items.Count == 0;
        _actions.IsEnabled = !context.IsPreviewing && items.Count >= 2;
        _spacing.IsEnabled = items.Count >= 3;
        _hint.Text = "对齐保留各自锚点。父容器以当前显示器为准；等间距只按选区，需至少三项。" +
            (items.Count < context.Selection.Count ? " 已略过锁定、隐藏或铺满的元素。" : "");
        Vector delta = default;
        if (context.IsPreviewing && items.Count > 0 && items[0].Host.Parent is FreeCanvas canvas &&
            canvas.TryGetPreview(items[0].Host, out var preview))
            delta = preview.Position - items[0].Rect.Position;
        _x.Text = delta.X.ToString("0.##", CultureInfo.CurrentCulture);
        _y.Text = delta.Y.ToString("0.##", CultureInfo.CurrentCulture);
    }

    void Commit(TextBox box) {
        if (_context is not { IsPreviewing: false } context)
            return;
        var items = Snapshot();
        if (items.Count > 0 && double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
            double.IsFinite(value) && value != 0 && context.ParentToOverlay.TryInvert(out _)) {
            var limits = MovementLimits.For(items[0].Host, context.OverlaySize, context.ParentToOverlay);
            foreach (var item in items)
                limits.Include(item.Host, item.Placement);
            var delta = limits.ConstrainParent(box == _x ? new Vector(value, 0) : new Vector(0, value));
            foreach (var item in items)
                item.Move(delta);
        }
        Refresh();
    }

    void Arrange(bool horizontal, double? anchor) {
        if (_context is not { IsPreviewing: false })
            return;
        var items = Snapshot();
        if (items.Count < (anchor.HasValue ? 2 : 3))
            return;
        double Start(Item item) => horizontal ? item.Rect.Left : item.Rect.Top;
        double Length(Item item) => horizontal ? item.Rect.Width : item.Rect.Height;
        double start, span;
        if (anchor.HasValue && _reference.SelectedIndex == 1) {
            // The selection shares a parent; use its local layout extent on
            // the active display, not the transformed canvas on the overlay.
            var parent = items[0].ParentSize;
            start = 0;
            span = horizontal ? parent.Width : parent.Height;
            if (!double.IsFinite(span) || span <= 0) {
                _hint.Text = "父容器尚未完成布局。";
                return;
            }
            if (items[0].Host.Parent is FreeCanvas { Viewport: { } viewport }) {
                var measure = horizontal ? viewport.MeasureConstraint.Width : viewport.MeasureConstraint.Height;
                var visible = horizontal ? viewport.ViewportSize.Width : viewport.ViewportSize.Height;
                // Auto and overflowing scroll axes can be resized by moving
                // these very children, changing the edge just used to align them.
                const double rounding = 0.5;
                if (!double.IsFinite(measure) || viewport.CanScroll &&
                    (span > visible + rounding || items.Any(item => Length(item) > span + rounding))) {
                    _hint.Text = "父容器此方向的尺寸可能随内容变化，请改用选区对齐。";
                    return;
                }
            }
        } else {
            start = items.Min(Start);
            span = items.Max(item => Start(item) + Length(item)) - start;
        }
        double gap = (span - items.Sum(Length)) / (items.Count - 1);
        if (!anchor.HasValue && gap < -1e-6) {
            _hint.Text = "选区空间不足，请先拉开最外侧的元素。";
            return;
        }
        double cursor = start;
        foreach (var item in items.OrderBy(i => Start(i) + Length(i) / 2)) {
            double destination = anchor is { } fraction ? start + (span - Length(item)) * fraction : cursor;
            double offset = destination - Start(item);
            item.Move(horizontal ? new Vector(offset, 0) : new Vector(0, offset));
            cursor += Length(item) + gap;
        }
        Refresh();
    }
}
