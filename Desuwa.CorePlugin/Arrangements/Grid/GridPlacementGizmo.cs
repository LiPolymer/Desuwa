using Avalonia;
using Avalonia.Input;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Arrangements.Grid;

internal sealed class GridPlacementGizmo : IGizmo<GridArrangement> {
    GizmoContext? _context;

    public void Mount(GridArrangement target, GizmoContext context) {
        _context = context;
        context.BeginGesture = pointer => context.Host.Parent is GridPanel panel
            ? new Drag(panel, context, pointer.Position) : null;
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
        _context.BeginGesture = null;
        _context.KeyPressed = null;
        _context = null;
    }

    static GridCell Offset(GridCell cell, GridCell offset) => new(cell.Row + offset.Row, cell.Column + offset.Column);

    sealed class Drag : IGizmoGesture {
        readonly record struct Item(GridPanel.Slot Slot, GridCell Origin, GridCell? Pin);
        readonly Item[] _items;
        readonly GridPanel _panel;
        readonly GizmoContext _context;
        readonly Point _origin;
        readonly Size _pitch;
        GridCell _offset;

        public Drag(GridPanel panel, GizmoContext context, Point start) {
            _panel = panel;
            panel.UpdateLayout();
            _context = context;
            _origin = context.ToParent(start);
            _pitch = panel.Pitch;
            _items = new Item[context.Selection.Count];
            for (int i = 0; i < _items.Length; i++) {
                var slot = panel[context.Selection[i]];
                _items[i] = new Item(slot, slot.Position, slot.Placement.Cell);
            }
        }

        public void Update(GizmoPointer pointer) {
            var delta = _context.ToParent(pointer.Position) - _origin;
            var offset = new GridCell((int)Math.Round(delta.Y / _pitch.Height), (int)Math.Round(delta.X / _pitch.Width));
            if (_offset == offset)
                return;
            foreach (var item in _items) {
                if (!_panel.CanPlace(Offset(item.Origin, offset), _context.Selection)) {
                    Cancel();
                    return;
                }
            }
            // Preview the reflow on this display only. Nothing is promoted or saved until release.
            _offset = offset;
            foreach (var item in _items)
                item.Slot.Preview = offset == default ? null : Offset(item.Origin, offset);
            _panel.InvalidateMeasure();
        }

        public void Complete(GizmoPointer pointer) {
            Update(pointer);
            foreach (var item in _items) {
                if (item.Pin != item.Slot.Placement.Cell) {
                    Cancel();
                    return;
                }
            }
            if (_offset == default)
                return;
            foreach (var item in _items)
                item.Slot.Placement.Cell = item.Slot.Preview;
            Cancel();
        }

        public void Cancel() {
            if (_offset == default)
                return;
            _offset = default;
            foreach (var item in _items)
                item.Slot.Preview = null;
            _panel.InvalidateMeasure();
        }
    }
}
