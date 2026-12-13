using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal sealed class ResizeHandles : Canvas, IDisposable {
    const double GripSize = 12;
    static readonly (int X, int Y, StandardCursorType Cursor)[] Grips = [
        (-1, -1, StandardCursorType.TopLeftCorner), (0, -1, StandardCursorType.SizeNorthSouth),
        (1, -1, StandardCursorType.TopRightCorner), (1, 0, StandardCursorType.SizeWestEast),
        (1, 1, StandardCursorType.BottomRightCorner), (0, 1, StandardCursorType.SizeNorthSouth),
        (-1, 1, StandardCursorType.BottomLeftCorner), (-1, 0, StandardCursorType.SizeWestEast)
    ];
    readonly GizmoContext _context;
    readonly FreePlacement _placement;

    internal ResizeHandles(FreeArrangement layout, GizmoContext context) {
        _context = context;
        _placement = layout.GetPlacement(context.Host.Context.Element);
        var accent = context.Host.TryFindResource("AccentFillColorDefaultBrush", out var resource)
            ? resource as IBrush : null;
        foreach (var grip in Grips) {
            Children.Add(new Border {
                Width = GripSize, Height = GripSize, CornerRadius = new CornerRadius(2),
                Background = Brushes.White, BorderBrush = accent ?? Brushes.DodgerBlue,
                BorderThickness = new Thickness(2), Cursor = new Cursor(grip.Cursor)
            });
        }
        _placement.PropertyChanged += OnPlacementChanged;
        context.GeometryChanged += PositionHandles;
        PositionHandles();
    }

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(FreePlacement.HorizontalPin) or nameof(FreePlacement.VerticalPin))
            PositionHandles();
    }

    void PositionHandles() {
        var host = _context.Host;
        if (_placement.IsFill) {
            foreach (var child in Children)
                child.IsVisible = false;
            return;
        }
        var visible = new Rect(_context.OverlaySize);
        for (var parent = host.GetVisualParent(); parent != null; parent = parent.GetVisualParent()) {
            if (parent.ClipToBounds && parent.TransformToVisual(host) is { } transform)
                visible = visible.Intersect(new Rect(parent.Bounds.Size).TransformToAABB(transform * _context.LocalToOverlay));
        }
        var size = _context.TargetSize;
        var matrix = _context.LocalToOverlay;
        var center = _context.ToOverlay(new Point(size.Width / 2, size.Height / 2));
        var x = Reach(new Vector(matrix.M11, matrix.M12), size.Width);
        var y = Reach(new Vector(matrix.M21, matrix.M22), size.Height);
        for (int i = 0; i < Grips.Length; i++) {
            var grip = Grips[i];
            var handle = Children[i];
            var edge = _context.ToOverlay(new Point((grip.X + 1) * size.Width / 2, (grip.Y + 1) * size.Height / 2));
            handle.IsVisible = host.IsEffectivelyVisible && visible.Contains(edge);
            var position = center + x * grip.X + y * grip.Y;
            SetLeft(handle, position.X - GripSize / 2);
            SetTop(handle, position.Y - GripSize / 2);
        }
    }

    // Keep opposing grips distinct and the center draggable even on a 1-DIP slot.
    static Vector Reach(Vector axis, double length) {
        var scale = axis.Length;
        return scale == 0 ? default : axis * Math.Max(length / 2, (GripSize + 1) / scale);
    }

    internal IGizmoGesture? BeginResize(FreeArrangement layout, Point pointer) {
        if (_placement.IsFill || _context.Host.Parent is not FreeCanvas canvas)
            return null;
        for (int i = Grips.Length - 1; i >= 0; i--) {
            var handle = Children[i];
            if (handle.IsVisible && handle.Bounds.Contains(pointer)) {
                var grip = Grips[i];
                return new Resize(layout, _context, canvas, pointer, grip.X, grip.Y);
            }
        }
        return null;
    }

    public void Dispose() {
        _placement.PropertyChanged -= OnPlacementChanged;
        _context.GeometryChanged -= PositionHandles;
        foreach (var handle in Children)
            handle.Cursor?.Dispose();
    }

    sealed class Resize : IGizmoGesture {
        readonly ElementHost _host;
        readonly FreeCanvas _canvas;
        readonly FreePlacement _placement;
        readonly FreeSlot _start;
        readonly Rect _bounds;
        readonly MovementLimits _limits;
        readonly Point _origin;
        readonly int _horizontal, _vertical;

        public Resize(FreeArrangement layout, GizmoContext context, FreeCanvas canvas, Point origin, int horizontal, int vertical) {
            _host = context.Host;
            _canvas = canvas;
            _placement = layout.GetPlacement(_host.Context.Element);
            _start = _placement.Slot;
            _bounds = _placement.ResolveRect(canvas.Bounds.Size, _host.Bounds.Size);
            _limits = MovementLimits.For(_host, context.OverlaySize, context.ParentToOverlay);
            _origin = origin;
            _horizontal = horizontal;
            _vertical = vertical;
            _canvas.FrozenExtent = canvas.DesiredSize;
        }

        Rect Preview(GizmoPointer pointer) =>
            _limits.Resize(_bounds, _horizontal, _vertical, pointer.Position - _origin);

        public void Update(GizmoPointer pointer) => _canvas.SetPreview(_host, Preview(pointer));

        public void Complete(GizmoPointer pointer) {
            if (_host.Parent == _canvas && _placement.Slot == _start) {
                var rect = Preview(pointer);
                var containerSize = _canvas.Bounds.Size;
                _placement.ApplyRect(rect, containerSize,
                    updateHorizontal: _horizontal != 0,
                    updateVertical: _vertical != 0,
                    pinWidth: rect.Width != _bounds.Width,
                    pinHeight: rect.Height != _bounds.Height);
            }
            Cancel();
        }

        public void Cancel() {
            _canvas.FrozenExtent = null;
            _canvas.ClearPreview(_host);
        }
    }
}
