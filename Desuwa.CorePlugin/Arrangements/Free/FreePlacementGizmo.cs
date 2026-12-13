using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementGizmo : IGizmo<FreeArrangement> {
    GizmoContext? _context;

    public void Mount(FreeArrangement target, GizmoContext context) {
        _context = context;
        if (context.Selection.Count == 1)
            context.Visual = new ResizeHandles(context);
        context.BeginGesture = pointer =>
            (context.Visual as ResizeHandles)?.BeginResize(target, pointer.Position)
            ?? new Drag(target, context, pointer.Position);
        context.KeyPressed = (key, modifiers) => {
            if ((modifiers & ~KeyModifiers.Shift) != 0)
                return false;
            var step = modifiers == KeyModifiers.Shift ? 10 : 1;
            var offset = key switch {
                Key.Left => new Vector(-step, 0),
                Key.Right => new Vector(step, 0),
                Key.Up => new Vector(0, -step),
                Key.Down => new Vector(0, step),
                _ => default
            };
            if (offset == default)
                return false;
            var hosts = context.Selection;
            var limits = MovementLimits.For(hosts[0], context.OverlaySize, context.ParentToOverlay);
            for (int i = 0; i < hosts.Count; i++) {
                var host = hosts[i];
                limits.Include(host, target.GetPlacement(host.Context.Element));
            }
            var delta = limits.Constrain(offset);
            for (int i = 0; i < hosts.Count; i++) {
                var host = hosts[i];
                var placement = target.GetPlacement(host.Context.Element);
                placement.Position += delta;
            }
            return true;
        };
    }

    public void Unmount() {
        if (_context is not null) {
            if (_context.Visual is ResizeHandles handles) {
                handles.Dispose();
                _context.Visual = null;
            }
            _context.BeginGesture = null;
            _context.KeyPressed = null;
            _context = null;
        }
    }

    sealed class Drag : IGizmoGesture {
        readonly record struct Item(ElementHost Host, FreePlacement Placement, FreeSlot Start);
        readonly Item[] _items;
        readonly Point _origin;
        readonly MovementLimits _limits;
        readonly FreeArrangement _arrangement;

        public Drag(FreeArrangement arrangement, GizmoContext context, Point point) {
            _arrangement = arrangement;
            _limits = MovementLimits.For(context.Selection[0], context.OverlaySize, context.ParentToOverlay);
            _origin = point;
            _items = new Item[context.Selection.Count];
            for (int i = 0; i < _items.Length; i++) {
                var host = context.Selection[i];
                var placement = arrangement.GetPlacement(host.Context.Element);
                _limits.Include(host, placement);
                _items[i] = new Item(host, placement, placement.Slot);
            }
        }

        public void Update(GizmoPointer pointer) {
            // Keep the preview local. Other displays and saves see the last committed values.
            var delta = _limits.Constrain(pointer.Position - _origin);
            foreach (var item in _items) {
                Canvas.SetLeft(item.Host, item.Start.Position.X + delta.X);
                Canvas.SetTop(item.Host, item.Start.Position.Y + delta.Y);
            }
        }

        public void Complete(GizmoPointer pointer) {
            foreach (var item in _items) {
                if (item.Placement.Slot != item.Start) {
                    Cancel();
                    return;
                }
            }
            var delta = _limits.Constrain(pointer.Position - _origin);
            foreach (var item in _items)
                item.Placement.Position = item.Start.Position + delta;
            RestorePreview();
        }

        public void Cancel() => RestorePreview();

        void RestorePreview() {
            foreach (var item in _items) {
                if (item.Host.Context.Lifetime.IsCancellationRequested ||
                    item.Host.Context.Element.Parent?.Arrangement != _arrangement)
                    continue;
                var position = item.Placement.Position;
                Canvas.SetLeft(item.Host, position.X);
                Canvas.SetTop(item.Host, position.Y);
            }
        }
    }
}
