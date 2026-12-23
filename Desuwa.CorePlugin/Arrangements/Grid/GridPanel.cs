using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Grid;

// A sparse grid: one entry per host, not a RowDefinition for every intervening
// row. A surrounding Canvas or ScrollViewer may offer infinity on both axes.
internal sealed class GridPanel : Panel, IArrangementPresenter {
    readonly GridArrangement _layout;
    readonly IDriverValues? _drivers;
    readonly IDisposable? _driverHandle;
    readonly Dictionary<ElementHost, Slot> _slots = [];
    readonly Dictionary<GridCell, ElementHost> _reserved = [];
    Size _cellSize;

    public Panel Panel => this;
    internal Size Pitch { get; private set; }
    internal int ColumnLimit { get; private set; } = GridArrangement.MaxColumns;
    internal Slot this[ElementHost host] => _slots[host];

    internal sealed class Slot(GridPlacement placement) {
        bool _notifyPending;
        internal GridPlacement Placement { get; } = placement;
        internal GridCell? Preview { get; set; }
        internal GridCell? Requested => Preview ?? Placement.Cell;
        internal event Action? PositionChanged;
        internal GridCell Position {
            get;
            set {
                if (field == value)
                    return;
                field = value;
                if (!_notifyPending) {
                    _notifyPending = true;
                    Dispatcher.UIThread.Post(() => {
                        _notifyPending = false;
                        PositionChanged?.Invoke();
                    }, DispatcherPriority.Background);
                }
            }
        }
    }

    public GridPanel(GridArrangement layout, ElementContext? context = null) {
        _layout = layout;
        layout.PropertyChanged += OnChanged;
        if (context != null)
            _drivers = context.BindDrivers(layout, _ => InvalidateMeasure(), out _driverHandle);
    }

    public void Attach(ElementHost child) {
        var placement = _layout.GetPlacement(child.Context.Element);
        _slots.Add(child, new Slot(placement));
        placement.PropertyChanged += OnChanged;
        InvalidateMeasure();
    }

    public void Detach(ElementHost child) {
        if (_slots.Remove(child, out var slot)) {
            slot.Placement.PropertyChanged -= OnChanged;
            InvalidateMeasure();
        }
    }

    public void Dispose() {
        _driverHandle?.Dispose();
        _layout.PropertyChanged -= OnChanged;
        foreach (var slot in _slots.Values)
            slot.Placement.PropertyChanged -= OnChanged;
        _slots.Clear();
        _reserved.Clear();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs args) => InvalidateMeasure();

    internal bool CanPlace(GridCell cell, IReadOnlyList<ElementHost> selection) =>
        cell.IsValid && cell.Column < ColumnLimit &&
        (!_reserved.TryGetValue(cell, out var owner) || selection.Contains(owner));

    protected override Size MeasureOverride(Size availableSize) {
        _reserved.Clear();
        ColumnLimit = GridArrangement.MaxColumns;
        if (Children.Count == 0)
            return default;

        int columns = _layout.Columns;
        double colSpacing = Math.Clamp(
            _drivers?.Get(GridArrangement.ColumnSpacingField, _layout.ColumnSpacing) ?? _layout.ColumnSpacing,
            0, Layouts.MaxSpacing);
        double rowSpacing = Math.Clamp(
            _drivers?.Get(GridArrangement.RowSpacingField, _layout.RowSpacing) ?? _layout.RowSpacing,
            0, Layouts.MaxSpacing);
        bool stretchColumns = _layout.ColumnSizing == GridColumnSizing.EqualStretch && !double.IsInfinity(availableSize.Width);
        double stretchWidth = double.PositiveInfinity;
        if (stretchColumns) {
            // EqualStretch has no horizontal scroll. Keep authored pins visible after reducing
            // the automatic column count, but never let a drag create an unreachable column.
            ColumnLimit = columns;
            foreach (ElementHost host in Children) {
                if (host.IsVisible && _slots[host].Placement.Cell is { } pin)
                    ColumnLimit = Math.Max(ColumnLimit, pin.Column + 1);
            }
            int gaps = ColumnLimit - 1;
            if (gaps > 0)
                colSpacing = Math.Min(colSpacing, Math.Max(0, availableSize.Width - ColumnLimit) / gaps);
            stretchWidth = Math.Max(1, (availableSize.Width - gaps * colSpacing) / ColumnLimit);
        }
        var childConstraint = stretchColumns
            ? new Size(stretchWidth, double.PositiveInfinity)
            : new Size(double.PositiveInfinity, double.PositiveInfinity);

        double width = stretchColumns ? stretchWidth : 1;
        double height = 1;
        int visibleCount = 0;
        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            visibleCount++;
            host.Measure(childConstraint);
            if (!stretchColumns)
                width = Math.Max(width, host.DesiredSize.Width);
            height = Math.Max(height, host.DesiredSize.Height);
            if (_slots[host].Requested is { } cell)
                _reserved.TryAdd(cell, host);
        }
        if (visibleCount == 0)
            return default;

        // Reserve every pin before filling holes, regardless of sibling order.
        int next = 0, lastRow = 0, lastColumn = 0;
        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            var slot = _slots[host];
            if (slot.Requested is not { } cell || _reserved[cell] != host) {
                do {
                    cell = new GridCell(next / columns, next % columns);
                    next++;
                } while (_reserved.ContainsKey(cell));
            }
            slot.Position = cell;
            lastRow = Math.Max(lastRow, cell.Row);
            lastColumn = Math.Max(lastColumn, cell.Column);
        }
        _cellSize = new Size(width, height);
        Pitch = new Size(width + colSpacing, height + rowSpacing);
        double totalWidth = stretchColumns ? availableSize.Width : lastColumn * Pitch.Width + width;
        return new Size(totalWidth, lastRow * Pitch.Height + height);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        foreach (ElementHost host in Children) {
            if (!host.IsVisible)
                continue;
            var cell = _slots[host].Position;
            var origin = new Point(cell.Column * Pitch.Width, cell.Row * Pitch.Height);
            host.Arrange(new Rect(origin, _cellSize));
        }
        return finalSize;
    }
}
