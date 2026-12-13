using Avalonia;
using Avalonia.Input;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

public sealed class FreePlacementGizmo : IGizmo<FreeArrangement> {
    internal static bool AutoAdjustAlignmentOnDrag {
        get;
        set {
            if (field == value)
                return;
            field = value;
            AutoAdjustAlignmentChanged?.Invoke();
        }
    } = true;

    internal static event Action? AutoAdjustAlignmentChanged;

    GizmoContext? _context;

    public void Mount(FreeArrangement target, GizmoContext context) {
        _context = context;
        if (context.Selection.Count == 1)
            context.Visual = new ResizeHandles(target, context);
        context.BeginGesture = pointer => {
            if (context.Visual is ResizeHandles handles && handles.BeginResize(target, pointer.Position) is { } resize)
                return resize;
            if (context.Selection.Count == 0 || context.Selection[0].Parent is not FreeCanvas canvas)
                return null;
            bool anyMovable = false;
            for (int i = 0; i < context.Selection.Count; i++) {
                if (!target.GetPlacement(context.Selection[i].Context.Element).IsFill) {
                    anyMovable = true;
                    break;
                }
            }
            return anyMovable ? new Drag(target, context, canvas, pointer.Position) : null;
        };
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
            int movableCount = 0;
            for (int i = 0; i < hosts.Count; i++) {
                var host = hosts[i];
                var placement = target.GetPlacement(host.Context.Element);
                if (placement.IsFill)
                    continue;
                limits.Include(host, placement);
                movableCount++;
            }
            if (movableCount == 0)
                return false;
            var delta = limits.Constrain(offset);
            for (int i = 0; i < hosts.Count; i++) {
                var host = hosts[i];
                var placement = target.GetPlacement(host.Context.Element);
                if (!placement.IsFill)
                    placement.ApplyDelta(delta);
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
        readonly record struct Item(ElementHost Host, FreePlacement Placement, FreeSlot Start, Rect StartRect);
        readonly Item[] _items;
        readonly Point _origin;
        readonly MovementLimits _limits;
        readonly FreeCanvas _canvas;

        public Drag(FreeArrangement arrangement, GizmoContext context, FreeCanvas canvas, Point point) {
            _canvas = canvas;
            _limits = MovementLimits.For(context.Selection[0], context.OverlaySize, context.ParentToOverlay);
            _origin = point;
            var movable = new List<Item>(context.Selection.Count);
            var canvasSize = canvas.Bounds.Size;
            for (int i = 0; i < context.Selection.Count; i++) {
                var host = context.Selection[i];
                var placement = arrangement.GetPlacement(host.Context.Element);
                if (placement.IsFill)
                    continue;
                _limits.Include(host, placement);
                var startRect = placement.ResolveRect(canvasSize, host.Bounds.Size);
                movable.Add(new Item(host, placement, placement.Slot, startRect));
            }
            _items = movable.ToArray();
        }

        public void Update(GizmoPointer pointer) {
            // Keep the preview local. Other displays and saves see the last committed values.
            var delta = _limits.Constrain(pointer.Position - _origin);
            foreach (var item in _items)
                _canvas.SetPreview(item.Host, new Rect(item.StartRect.Position + delta, item.StartRect.Size));
        }

        public void Complete(GizmoPointer pointer) {
            foreach (var item in _items) {
                if (item.Placement.Slot != item.Start) {
                    Cancel();
                    return;
                }
            }
            var delta = _limits.Constrain(pointer.Position - _origin);
            RestorePreview();
            var canvasSize = _canvas.Bounds.Size;
            foreach (var item in _items) {
                item.Placement.ApplyDelta(delta);
                if (!AutoAdjustAlignmentOnDrag)
                    continue;
                var finalRect = new Rect(item.StartRect.Position + delta, item.StartRect.Size);
                if (canvasSize.Width > 0 && item.Placement.HorizontalPin != HorizontalPin.Stretch) {
                    double cx = (finalRect.Left + finalRect.Width / 2) / canvasSize.Width;
                    var nextH = Math.Abs(cx - 0.5) <= 0.12
                        ? HorizontalPin.Center
                        : (cx < 0.5 ? HorizontalPin.Left : HorizontalPin.Right);
                    item.Placement.ConvertHorizontalPin(nextH, canvasSize.Width, finalRect.X, finalRect.Width);
                }
                if (canvasSize.Height > 0 && item.Placement.VerticalPin != VerticalPin.Stretch) {
                    double cy = (finalRect.Top + finalRect.Height / 2) / canvasSize.Height;
                    var nextV = Math.Abs(cy - 0.5) <= 0.12
                        ? VerticalPin.Center
                        : (cy < 0.5 ? VerticalPin.Top : VerticalPin.Bottom);
                    item.Placement.ConvertVerticalPin(nextV, canvasSize.Height, finalRect.Y, finalRect.Height);
                }
            }
        }

        public void Cancel() => RestorePreview();

        void RestorePreview() {
            foreach (var item in _items)
                _canvas.ClearPreview(item.Host);
        }
    }
}
