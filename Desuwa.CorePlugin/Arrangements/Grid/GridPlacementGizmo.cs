using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Arrangements.Grid;

internal sealed class GridPlacementGizmo : IGizmo<GridArrangement> {
    GizmoContext? _context;
    Canvas? _overlay;
    CellOverlay? _cells;
    GizmoReadout? _readout;
    IBrush _accent = Brushes.DodgerBlue;
    IBrush _critical = Brushes.Red;

    public void Mount(GridArrangement target, GizmoContext context) {
        _context = context;
        _accent = Brush(context, "AccentFillColorDefaultBrush", Brushes.DodgerBlue);
        _critical = Brush(context, "SystemFillColorCriticalBrush", Brushes.Red);

        _cells = new CellOverlay(this) { IsHitTestVisible = false };
        _readout = new GizmoReadout(context, _accent);
        _overlay = new Canvas {
            IsHitTestVisible = false,
            IsVisible = false,
            Children = { _cells, _readout }
        };
        ResizeOverlay();

        context.Visual = _overlay;
        context.GeometryChanged += ResizeOverlay;
        context.BeginGesture = pointer => context.Host.Parent is GridPanel panel && context.ParentToOverlay.TryInvert(out _)
            ? new Drag(this, panel, context, pointer.Position) : null;
        context.KeyPressed = (key, modifiers) => {
            if (modifiers != KeyModifiers.None || context.Host.Parent is not GridPanel panel)
                return false;
            var delta = key switch {
                Key.Left => new GridCell(0, -1),
                Key.Right => new GridCell(0, 1),
                Key.Up => new GridCell(-1, 0),
                Key.Down => new GridCell(1, 0),
                _ => default
            };
            if (delta == default)
                return false;
            panel.UpdateLayout();
            foreach (var host in context.Selection) {
                if (!panel.CanPlace(Offset(panel[host].Position, delta), context.Selection))
                    return true;
            }
            foreach (var host in context.Selection) {
                var slot = panel[host];
                slot.Placement.Cell = Offset(slot.Position, delta);
            }
            return true;
        };
    }

    public void Unmount() {
        if (_context == null)
            return;
        _context.GeometryChanged -= ResizeOverlay;
        _context.BeginGesture = null;
        _context.KeyPressed = null;
        _context.Visual = null;
        _overlay?.Children.Clear();
        _overlay = null;
        _cells = null;
        _readout = null;
        _context = null;
    }

    void ResizeOverlay() {
        if (_context == null || _overlay == null || _cells == null)
            return;
        var size = _context.OverlaySize;
        _overlay.Width = size.Width;
        _overlay.Height = size.Height;
        _cells.Width = size.Width;
        _cells.Height = size.Height;
        _cells.InvalidateVisual();
    }

    void ShowOverlay(GridCell[] targets, Size pitch, Size cellSize, bool valid, GridCell primaryTarget, Point pointer, bool outside = false) {
        if (_overlay == null || _cells == null || _readout == null)
            return;
        ResizeOverlay();
        _cells.Update(targets, pitch, cellSize, valid);
        var label = valid
            ? $"第 {primaryTarget.Row + 1} 行 · 第 {primaryTarget.Column + 1} 列"
            : outside ? "超出网格范围" : "该位置已固定其他项目";
        _readout.BorderBrush = valid ? _accent : _critical;
        _readout.Show(label, null, pointer, new Size(_overlay.Width, _overlay.Height));
        _overlay.IsVisible = true;
    }

    void HideOverlay() {
        _readout?.Hide();
        if (_overlay != null)
            _overlay.IsVisible = false;
        _cells?.Clear();
    }

    static IBrush Brush(GizmoContext context, string key, IBrush fallback) =>
        context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    static GridCell Offset(GridCell cell, GridCell offset) => new(cell.Row + offset.Row, cell.Column + offset.Column);

    sealed class CellOverlay(GridPlacementGizmo owner) : Control {
        GridCell[] _targets = [];
        Size _pitch;
        Size _cellSize;
        bool _valid;

        public void Update(GridCell[] targets, Size pitch, Size cellSize, bool valid) {
            _targets = targets;
            _pitch = pitch;
            _cellSize = cellSize;
            _valid = valid;
            InvalidateVisual();
        }

        public void Clear() {
            if (_targets.Length == 0)
                return;
            _targets = [];
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            if (_targets.Length == 0 || owner._context == null || _cellSize.Width <= 0 || _cellSize.Height <= 0)
                return;
            var m = owner._context.ParentToOverlay;
            var brush = _valid ? owner._accent : owner._critical;
            var border = new Pen(brush, 1.5);
            foreach (var cell in _targets) {
                var x = cell.Column * _pitch.Width;
                var y = cell.Row * _pitch.Height;
                var geometry = new StreamGeometry();
                using (var g = geometry.Open()) {
                    g.BeginFigure(new Point(x, y).Transform(m), true);
                    g.LineTo(new Point(x + _cellSize.Width, y).Transform(m));
                    g.LineTo(new Point(x + _cellSize.Width, y + _cellSize.Height).Transform(m));
                    g.LineTo(new Point(x, y + _cellSize.Height).Transform(m));
                    g.EndFigure(true);
                }
                using (context.PushOpacity(_valid ? 0.18 : 0.22))
                    context.DrawGeometry(brush, null, geometry);
                context.DrawGeometry(null, border, geometry);
            }
        }
    }

    sealed class Drag : IGizmoGesture {
        readonly record struct Item(GridPanel.Slot Slot, GridCell Origin, GridCell? Pin);
        readonly GridPlacementGizmo _owner;
        readonly Item[] _items;
        readonly GridCell[] _targets;
        readonly GridCell _primaryOrigin;
        readonly GridPanel _panel;
        readonly GizmoContext _context;
        readonly Point _origin;
        readonly Point _startOverlay;
        readonly Matrix _toParent;
        readonly Size _pitch;
        readonly Size _cellSize;
        GridCell _offset;
        bool _dragging;

        public Drag(GridPlacementGizmo owner, GridPanel panel, GizmoContext context, Point start) {
            _owner = owner;
            _panel = panel;
            panel.UpdateLayout();
            _context = context;
            _startOverlay = start;
            _toParent = context.ParentToOverlay.Invert();
            _origin = start.Transform(_toParent);
            _pitch = panel.Pitch;
            _cellSize = context.Host.Bounds.Size;
            _primaryOrigin = panel[context.Host].Position;
            _items = new Item[context.Selection.Count];
            _targets = new GridCell[_items.Length];
            for (int i = 0; i < _items.Length; i++) {
                var slot = panel[context.Selection[i]];
                _items[i] = new Item(slot, slot.Position, slot.Placement.Cell);
                _targets[i] = slot.Position;
            }
        }

        public void Update(GizmoPointer pointer) {
            if (!_dragging) {
                if (Math.Abs(pointer.Position.X - _startOverlay.X) < 3 &&
                    Math.Abs(pointer.Position.Y - _startOverlay.Y) < 3)
                    return;
                _dragging = true;
            }
            var delta = pointer.Position.Transform(_toParent) - _origin;
            var offset = new GridCell((int)Math.Round(delta.Y / _pitch.Height), (int)Math.Round(delta.X / _pitch.Width));
            bool valid = true, outside = false;
            for (int i = 0; i < _items.Length; i++) {
                var target = Offset(_items[i].Origin, offset);
                _targets[i] = target;
                if (!_panel.CanPlace(target, _context.Selection)) {
                    outside |= !target.IsValid || target.Column >= _panel.ColumnLimit;
                    valid = false;
                }
            }

            if (!valid) {
                ClearPreview();
                _owner.ShowOverlay(_targets, _pitch, _cellSize, false, Offset(_primaryOrigin, offset), pointer.Position, outside);
                return;
            }

            if (_offset != offset) {
                // Preview the reflow on this display only. Nothing is promoted or saved until release.
                _offset = offset;
                for (int i = 0; i < _items.Length; i++)
                    _items[i].Slot.Preview = offset == default ? null : _targets[i];
                _panel.InvalidateMeasure();
            }

            _owner.ShowOverlay(_targets, _pitch, _cellSize, true, Offset(_primaryOrigin, offset), pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            if (!_dragging) {
                _owner.HideOverlay();
                return;
            }
            Update(pointer);
            foreach (var item in _items) {
                if (item.Pin != item.Slot.Placement.Cell) {
                    Cancel();
                    return;
                }
            }
            if (_offset == default) {
                _owner.HideOverlay();
                return;
            }
            foreach (var item in _items)
                item.Slot.Placement.Cell = item.Slot.Preview;
            Cancel();
        }

        public void Cancel() {
            _owner.HideOverlay();
            ClearPreview();
        }

        void ClearPreview() {
            if (_offset == default)
                return;
            _offset = default;
            foreach (var item in _items)
                item.Slot.Preview = null;
            _panel.InvalidateMeasure();
        }
    }
}
