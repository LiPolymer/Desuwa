using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Arrangements.Free;

internal sealed class ResizeHandles : Canvas, IDisposable {
    const double HitSize = 20;
    const double CornerGripSize = 9;
    const double SideGripLong = 14;
    const double SideGripShort = 6;
    internal const double MinGripSpread = 13;

    static readonly (int X, int Y, StandardCursorType Cursor)[] Grips = [
        (-1, -1, StandardCursorType.TopLeftCorner), (0, -1, StandardCursorType.SizeNorthSouth),
        (1, -1, StandardCursorType.TopRightCorner), (1, 0, StandardCursorType.SizeWestEast),
        (1, 1, StandardCursorType.BottomRightCorner), (0, 1, StandardCursorType.SizeNorthSouth),
        (-1, 1, StandardCursorType.BottomLeftCorner), (-1, 0, StandardCursorType.SizeWestEast)
    ];

    static readonly BoxShadows GripShadow = new(new BoxShadow {
        OffsetX = 0, OffsetY = 1, Blur = 3, Color = Color.FromArgb(96, 0, 0, 0)
    });
    static readonly ScaleTransform HoverScale = new(1.15, 1.15);

    readonly GizmoContext _context;
    readonly FreePlacement _placement;
    readonly IBrush _accent;
    readonly Border[] _handles = new Border[Grips.Length];
    readonly Border[] _grips = new Border[Grips.Length];
    readonly Cursor[] _cursors = new Cursor[Grips.Length];
    readonly GizmoReadout _readout;
    bool _isMoving;
    int _activeGrip = -1;

    internal DragFeedbackLayer Feedback { get; }

    internal ResizeHandles(FreeArrangement layout, GizmoContext context) {
        _context = context;
        _placement = layout.GetPlacement(context.Host.Context.Element);
        _accent = Brush("AccentFillColorDefaultBrush", Brushes.DodgerBlue);

        _readout = new GizmoReadout(context, _accent, MinGripSpread);
        Feedback = new DragFeedbackLayer(context, _placement, _accent, _readout) { ZIndex = 0 };
        Children.Add(Feedback);

        for (int i = 0; i < Grips.Length; i++) {
            var grip = Grips[i];
            bool isCorner = grip.X != 0 && grip.Y != 0;
            bool isHorizontalSide = grip.Y == 0;
            var inner = new Border {
                Width = isCorner ? CornerGripSize : (isHorizontalSide ? SideGripShort : SideGripLong),
                Height = isCorner ? CornerGripSize : (isHorizontalSide ? SideGripLong : SideGripShort),
                CornerRadius = new CornerRadius(isCorner ? 2.5 : 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.White,
                BorderBrush = _accent,
                BorderThickness = new Thickness(1.5),
                BoxShadow = GripShadow,
                RenderTransformOrigin = RelativePoint.Center
            };
            var cursor = new Cursor(grip.Cursor);
            var handle = new Border {
                Width = HitSize,
                Height = HitSize,
                ZIndex = 10,
                Background = Brushes.Transparent,
                Cursor = cursor,
                Child = inner
            };
            handle.PointerEntered += OnHandlePointerEntered;
            handle.PointerExited += OnHandlePointerExited;
            _handles[i] = handle;
            _grips[i] = inner;
            _cursors[i] = cursor;
            Children.Add(handle);
        }

        Children.Add(_readout);

        _placement.PropertyChanged += OnPlacementChanged;
        context.GeometryChanged += PositionHandles;
        PositionHandles();
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    void OnHandlePointerEntered(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border inner }) {
            inner.Background = _accent;
            inner.BorderBrush = Brushes.White;
            inner.RenderTransform = HoverScale;
        }
    }

    void OnHandlePointerExited(object? sender, PointerEventArgs e) {
        if (sender is Border handle) {
            int index = Array.IndexOf(_handles, handle);
            if (index >= 0 && index != _activeGrip)
                ResetGripStyle(index);
        }
    }

    void ResetGripStyle(int index) {
        var inner = _grips[index];
        if (_handles[index].IsPointerOver) {
            inner.Background = _accent;
            inner.BorderBrush = Brushes.White;
            inner.RenderTransform = HoverScale;
        } else {
            inner.Background = Brushes.White;
            inner.BorderBrush = _accent;
            inner.RenderTransform = null;
        }
    }

    internal void SetMoveDragActive(bool active) {
        if (_isMoving == active)
            return;
        _isMoving = active;
        if (active) {
            foreach (var handle in _handles)
                handle.IsVisible = false;
        } else {
            PositionHandles();
        }
    }

    internal void SetActiveGrip(int index) {
        int previous = _activeGrip;
        _activeGrip = index;
        for (int i = 0; i < _handles.Length; i++)
            _handles[i].Opacity = index < 0 || i == index ? 1.0 : 0.25;
        if (index >= 0) {
            _grips[index].Background = _accent;
            _grips[index].BorderBrush = Brushes.White;
            _grips[index].RenderTransform = HoverScale;
        } else if (previous >= 0) {
            ResetGripStyle(previous);
        }
        PositionHandles();
    }

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(FreePlacement.HorizontalPin) or nameof(FreePlacement.VerticalPin))
            PositionHandles();
    }

    void PositionHandles() {
        var overlaySize = _context.OverlaySize;
        Width = overlaySize.Width;
        Height = overlaySize.Height;

        var host = _context.Host;
        if (_placement.IsFill || _isMoving) {
            foreach (var handle in _handles)
                handle.IsVisible = false;
            return;
        }
        var visible = Feedback.VisibleArea();
        var size = _context.TargetSize;
        var matrix = _context.LocalToOverlay;
        var center = _context.ToOverlay(new Point(size.Width / 2, size.Height / 2));
        var x = Reach(new Vector(matrix.M11, matrix.M12), size.Width);
        var y = Reach(new Vector(matrix.M21, matrix.M22), size.Height);
        for (int i = 0; i < Grips.Length; i++) {
            var grip = Grips[i];
            var handle = _handles[i];
            var edge = _context.ToOverlay(new Point((grip.X + 1) * size.Width / 2, (grip.Y + 1) * size.Height / 2));
            handle.IsVisible = host.IsEffectivelyVisible && (i == _activeGrip || visible.Contains(edge));
            var position = center + x * grip.X + y * grip.Y;
            SetLeft(handle, position.X - HitSize / 2);
            SetTop(handle, position.Y - HitSize / 2);
        }
    }

    // Keep opposing grips distinct and the center draggable even on a 1-DIP slot.
    static Vector Reach(Vector axis, double length) {
        var scale = axis.Length;
        return scale == 0 ? default : axis * Math.Max(length / 2, MinGripSpread / scale);
    }

    internal IGizmoGesture? BeginResize(FreeArrangement layout, Point pointer) {
        if (_placement.IsFill || _context.Host.Parent is not FreeCanvas canvas)
            return null;
        for (int i = Grips.Length - 1; i >= 0; i--) {
            var handle = _handles[i];
            if (handle.IsVisible && handle.Bounds.Contains(pointer)) {
                var grip = Grips[i];
                return new Resize(this, layout, _context, canvas, pointer, grip.X, grip.Y, i);
            }
        }
        return null;
    }

    void ShowReadout(Rect rect, bool keepAspect, Point pointer, bool preferBelow) {
        string text = keepAspect
            ? $"{rect.Width:0} × {rect.Height:0} · 等比"
            : $"{rect.Width:0} × {rect.Height:0}";
        var overlayBounds = rect.TransformToAABB(_context.ParentToOverlay);
        _readout.Show(text, overlayBounds, pointer, _context.OverlaySize, preferBelow);
    }

    void HideReadout() => _readout.Hide();

    public void Dispose() {
        Feedback.Dispose();
        _placement.PropertyChanged -= OnPlacementChanged;
        _context.GeometryChanged -= PositionHandles;
        for (int i = 0; i < _handles.Length; i++) {
            _handles[i].PointerEntered -= OnHandlePointerEntered;
            _handles[i].PointerExited -= OnHandlePointerExited;
            _handles[i].Cursor = null;
            _cursors[i].Dispose();
        }
    }

    sealed class Resize : IGizmoGesture {
        readonly ResizeHandles _owner;
        readonly GizmoContext _context;
        readonly ElementHost _host;
        readonly FreeCanvas _canvas;
        readonly FreePlacement _placement;
        readonly FreeSlot _start;
        readonly Rect _bounds;
        readonly MovementLimits _limits;
        readonly Point _origin;
        readonly int _horizontal, _vertical;
        readonly bool _relativeResize;

        public Resize(ResizeHandles owner, FreeArrangement layout, GizmoContext context, FreeCanvas canvas, Point origin, int horizontal, int vertical, int gripIndex) {
            _owner = owner;
            _context = context;
            _host = context.Host;
            _canvas = canvas;
            _placement = layout.GetPlacement(_host.Context.Element);
            _start = _placement.Slot;
            _bounds = _placement.ResolveRect(canvas.Bounds.Size, _host.Bounds.Size);
            _limits = MovementLimits.For(_host, context.OverlaySize, context.ParentToOverlay);
            _origin = origin;
            _horizontal = horizontal;
            _vertical = vertical;
            bool relativeWidth = horizontal != 0 && _start.HorizontalPin == HorizontalPin.Relative;
            bool relativeHeight = vertical != 0 && _start.VerticalPin == VerticalPin.Relative;
            _relativeResize = relativeWidth || relativeHeight;
            _canvas.FrozenExtent = (relativeWidth ? null : canvas.DesiredSize.Width,
                                    relativeHeight ? null : canvas.DesiredSize.Height);
            _owner.SetActiveGrip(gripIndex);
        }

        bool IsAspectLocked(GizmoPointer pointer) =>
            _horizontal != 0 && _vertical != 0 &&
            pointer.Modifiers.HasFlag(KeyModifiers.Shift) &&
            _bounds.Width > 0 && _bounds.Height > 0;

        Rect Preview(GizmoPointer pointer, out bool keepAspect) {
            var offset = pointer.Position - _origin;
            var candidate = _limits.Resize(_bounds, _start, _horizontal, _vertical, offset);
            keepAspect = IsAspectLocked(pointer);
            if (!keepAspect)
                return candidate;

            double scaleX = candidate.Width / _bounds.Width;
            double scaleY = candidate.Height / _bounds.Height;
            double targetScale = Math.Abs(scaleX - 1) >= Math.Abs(scaleY - 1) ? scaleX : scaleY;

            var parentDelta = new Vector(
                _horizontal * (_bounds.Width * targetScale - _bounds.Width),
                _vertical * (_bounds.Height * targetScale - _bounds.Height));
            var matrix = _context.ParentToOverlay;
            var overlayDelta = new Vector(
                parentDelta.X * matrix.M11 + parentDelta.Y * matrix.M21,
                parentDelta.X * matrix.M12 + parentDelta.Y * matrix.M22);

            var clamped = _limits.Resize(_bounds, _start, _horizontal, _vertical, overlayDelta);
            double sW = clamped.Width / _bounds.Width;
            double sH = clamped.Height / _bounds.Height;
            double finalScale = targetScale >= 1 ? Math.Min(sW, sH) : Math.Max(sW, sH);

            double finalWidth = Math.Clamp(_bounds.Width * finalScale, FreePlacement.MinDimension, FreePlacement.MaxDimension);
            double finalHeight = Math.Clamp(_bounds.Height * finalScale, FreePlacement.MinDimension, FreePlacement.MaxDimension);
            double finalX = _horizontal < 0 ? _bounds.Right - finalWidth : _bounds.X;
            double finalY = _vertical < 0 ? _bounds.Bottom - finalHeight : _bounds.Y;
            return new Rect(finalX, finalY, finalWidth, finalHeight);
        }

        Rect LayoutPreview(Rect rect) {
            _canvas.SetPreview(_host, rect, _horizontal != 0, _vertical != 0);
            if (!_relativeResize)
                return rect;

            // Read the canvas extent from its actual arrange pass, including the
            // ScrollViewer's viewport floor and the other children.
            _canvas.UpdateLayout();
            return _host.Bounds;
        }

        public void Update(GizmoPointer pointer) {
            var rect = LayoutPreview(Preview(pointer, out bool keepAspect));
            var overlayBounds = rect.TransformToAABB(_context.ParentToOverlay);
            _owner.ShowReadout(rect, keepAspect, pointer.Position, _vertical > 0 && overlayBounds.Height > 120);
        }

        public void Complete(GizmoPointer pointer) {
            if (_host.Parent == _canvas && _placement.Slot == _start) {
                var rect = Preview(pointer, out _);
                if (_relativeResize)
                    LayoutPreview(rect);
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
            _owner.HideReadout();
            _owner.SetActiveGrip(-1);
            _canvas.FrozenExtent = default;
            _canvas.ClearPreview(_host);
        }
    }
}
