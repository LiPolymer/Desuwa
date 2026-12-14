using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using LayoutGrid = Avalonia.Controls.Grid;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementMultiInspector : UserControl, IInspector<IReadOnlyList<FreePlacement>> {
    readonly record struct Item(ElementHost Host, FreePlacement Placement, Rect Rect);

    readonly TextBox _x = new(), _y = new();
    InspectorContext? _context;
    IReadOnlyList<FreePlacement>? _placements;

    public FreePlacementMultiInspector() {
        var offsets = new LayoutGrid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto"), ColumnSpacing = 8 };
        AddField(offsets, 0, "ΔX", _x);
        AddField(offsets, 2, "ΔY", _y);
        var unit = new TextBlock { Text = "DIP", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        LayoutGrid.SetColumn(unit, 4);
        offsets.Children.Add(unit);

        Content = offsets;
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
            result.Add(new Item(host, slots[i], slots[i].ResolveRect(canvas.Bounds.Size, host.Bounds.Size)));
        }
        return result;
    }

    void Refresh() {
        if (_context is not { } context)
            return;
        var items = Snapshot();
        _x.IsReadOnly = _y.IsReadOnly = context.IsPreviewing || items.Count == 0;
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
                item.Placement.ApplyDelta(delta);
        }
        Refresh();
    }
}
