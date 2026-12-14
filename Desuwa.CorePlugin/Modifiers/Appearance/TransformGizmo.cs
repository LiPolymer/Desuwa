using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal sealed class TransformGizmo : Canvas, IGizmo<TransformModifier> {
    const double CornerHitSize = 20;
    const double RotateHitSize = 24;
    const double OriginHitSize = 22;
    const double RotateStemLength = 28;
    static readonly BoxShadows RestShadow = new(new BoxShadow { Blur = 4, OffsetY = 1, Color = Color.FromArgb(48, 0, 0, 0) });
    static readonly BoxShadows HoverShadow = new(new BoxShadow { Blur = 8, Spread = 1, OffsetY = 1, Color = Color.FromArgb(72, 0, 0, 0) });
    static readonly BoxShadows ReadoutShadow = new(new BoxShadow { Blur = 10, OffsetY = 2, Color = Color.FromArgb(40, 0, 0, 0) });
    static readonly ScaleTransform HoverScale = new(1.18, 1.18);
    static readonly IBrush OriginHoverFill = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));

    readonly record struct Snapshot(
        double Rotation, double ScaleX, double ScaleY, bool FlipX, bool FlipY,
        double OffsetX, double OffsetY, double OriginX, double OriginY) {
        internal static Snapshot From(TransformModifier m) =>
            new(m.Rotation, m.ScaleX, m.ScaleY, m.FlipX, m.FlipY, m.OffsetX, m.OffsetY, m.OriginX, m.OriginY);
    }

    TransformModifier _target = null!;
    TransformRuntime _runtime = null!;
    GizmoContext _context = null!;
    IBrush _accent = null!;
    FrameOverlay _frame = null!;
    readonly Border[] _corners = new Border[4];
    Border _rotateHandle = null!;
    Border _originHandle = null!;
    readonly TextBlock _readoutText = new() {
        FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false, IsHitTestVisible = false, MinWidth = 96, Height = 28,
        Padding = new Thickness(10, 0), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
        BoxShadow = ReadoutShadow
    };
    readonly Point[] _snapGridPoints = new Point[9];
    Cursor? _nwseCursor;
    Cursor? _neswCursor;
    Cursor? _rotateCursor;
    Cursor? _originCursor;
    bool _dragging;
    bool _rotating;
    bool _originDragging;
    int _snappedGridIndex = -1;

    public void Mount(TransformModifier target, GizmoContext context) {
        if (context.Host.GetRuntime(target) is not TransformRuntime runtime)
            return;
        _target = target;
        _runtime = runtime;
        _context = context;
        _accent = Brush("AccentFillColorDefaultBrush", MediaBrushes.DodgerBlue);

        _frame = new FrameOverlay(_accent) { IsHitTestVisible = false };
        Children.Add(_frame);

        _nwseCursor = new Cursor(StandardCursorType.TopLeftCorner);
        _neswCursor = new Cursor(StandardCursorType.TopRightCorner);
        string[] cornerNames = ["左上角缩放", "右上角缩放", "右下角缩放", "左下角缩放"];
        for (int i = 0; i < 4; i++) {
            var corner = _corners[i] = new Border {
                Width = CornerHitSize, Height = CornerHitSize, Background = MediaBrushes.Transparent,
                Cursor = i is 0 or 2 ? _nwseCursor : _neswCursor,
                Child = new Border {
                    Width = 10, Height = 10, CornerRadius = new CornerRadius(2),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Background = MediaBrushes.White, BorderBrush = _accent, BorderThickness = new Thickness(2),
                    BoxShadow = RestShadow, RenderTransformOrigin = RelativePoint.Center
                }
            };
            corner.PointerEntered += OnHandlePointerEntered;
            corner.PointerExited += OnHandlePointerExited;
            AutomationProperties.SetName(corner, cornerNames[i]);
            ToolTip.SetTip(corner, "拖动等比缩放（按住 Shift 自由缩放）");
            Children.Add(corner);
        }

        _rotateCursor = new Cursor(StandardCursorType.Hand);
        _rotateHandle = new Border {
            Width = RotateHitSize, Height = RotateHitSize, Background = MediaBrushes.Transparent,
            Cursor = _rotateCursor,
            Child = new Border {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = _accent, BorderBrush = MediaBrushes.White, BorderThickness = new Thickness(2),
                BoxShadow = RestShadow, RenderTransformOrigin = RelativePoint.Center
            }
        };
        _rotateHandle.PointerEntered += OnHandlePointerEntered;
        _rotateHandle.PointerExited += OnHandlePointerExited;
        AutomationProperties.SetName(_rotateHandle, "旋转手柄");
        ToolTip.SetTip(_rotateHandle, "拖动旋转（按住 Shift 按 15° 吸附）");
        Children.Add(_rotateHandle);

        _originCursor = new Cursor(StandardCursorType.SizeAll);
        _originHandle = new Border {
            Width = OriginHitSize, Height = OriginHitSize, Background = MediaBrushes.Transparent,
            Cursor = _originCursor,
            Child = new Border {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = MediaBrushes.Transparent, BoxShadow = RestShadow,
                RenderTransformOrigin = RelativePoint.Center,
                Child = new OriginGlyph(_accent) {
                    Width = 16, Height = 16, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        _originHandle.PointerEntered += OnOriginPointerEntered;
        _originHandle.PointerExited += OnOriginPointerExited;
        AutomationProperties.SetName(_originHandle, "变换中心");
        ToolTip.SetTip(_originHandle, "拖动调整变换中心（按住 Shift 吸附九宫格）");
        Children.Add(_originHandle);

        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", MediaBrushes.White);
        _readout.BorderBrush = _accent;
        _readoutText.Foreground = Brush("TextFillColorPrimaryBrush", MediaBrushes.Black);
        _readout.Child = _readoutText;
        Children.Add(_readout);

        context.Visual = this;
        context.BeginGesture = BeginGesture;
        context.KeyPressed = OnKeyPressed;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnTargetChanged;
        Refresh();
    }

    public void Unmount() {
        if (_context == null)
            return;
        _target.PropertyChanged -= OnTargetChanged;
        _context.GeometryChanged -= Refresh;
        _context.KeyPressed = null;
        _context.BeginGesture = null;
        _context.Visual = null;
        for (int i = 0; i < 4; i++) {
            if (_corners[i] is { } corner) {
                corner.PointerEntered -= OnHandlePointerEntered;
                corner.PointerExited -= OnHandlePointerExited;
                corner.Cursor = null;
            }
        }
        if (_rotateHandle != null) {
            _rotateHandle.PointerEntered -= OnHandlePointerEntered;
            _rotateHandle.PointerExited -= OnHandlePointerExited;
            _rotateHandle.Cursor = null;
        }
        if (_originHandle != null) {
            _originHandle.PointerEntered -= OnOriginPointerEntered;
            _originHandle.PointerExited -= OnOriginPointerExited;
            _originHandle.Cursor = null;
        }
        _nwseCursor?.Dispose();
        _nwseCursor = null;
        _neswCursor?.Dispose();
        _neswCursor = null;
        _rotateCursor?.Dispose();
        _rotateCursor = null;
        _originCursor?.Dispose();
        _originCursor = null;
    }

    static void OnHandlePointerEntered(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border visual }) {
            visual.BoxShadow = HoverShadow;
            visual.RenderTransform = HoverScale;
        }
    }

    static void OnHandlePointerExited(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border visual }) {
            visual.BoxShadow = RestShadow;
            visual.RenderTransform = null;
        }
    }

    static void OnOriginPointerEntered(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border visual }) {
            visual.BoxShadow = HoverShadow;
            visual.Background = OriginHoverFill;
            visual.RenderTransform = HoverScale;
        }
    }

    static void OnOriginPointerExited(object? sender, PointerEventArgs e) {
        if (sender is Border { Child: Border visual }) {
            visual.BoxShadow = RestShadow;
            visual.Background = MediaBrushes.Transparent;
            visual.RenderTransform = null;
        }
    }

    bool OnKeyPressed(Key key, KeyModifiers modifiers) {
        if (_dragging || (modifiers & ~KeyModifiers.Shift) != 0)
            return false;
        var step = modifiers == KeyModifiers.Shift ? 10 : 1;
        var (dx, dy) = key switch {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => (0, 0)
        };
        if (dx == 0 && dy == 0)
            return false;
        if (dx != 0)
            _target.OffsetX = Math.Clamp(Math.Round(_target.OffsetX + dx, 2), -TransformModifier.MaxOffset, TransformModifier.MaxOffset);
        if (dy != 0)
            _target.OffsetY = Math.Clamp(Math.Round(_target.OffsetY + dy, 2), -TransformModifier.MaxOffset, TransformModifier.MaxOffset);
        return true;
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    void OnTargetChanged(object? sender, PropertyChangedEventArgs e) {
        if (!_dragging)
            Refresh();
    }

    void Refresh() {
        if (_dragging)
            return;
        Width = _context.OverlaySize.Width;
        Height = _context.OverlaySize.Height;
        _frame.Width = Width;
        _frame.Height = Height;
        UpdateVisuals(_context.LocalToOverlay, Snapshot.From(_target));
    }

    void UpdateVisuals(Matrix localToOverlay, Snapshot state) {
        var size = _context.TargetSize;
        bool valid = size.Width > 0 && size.Height > 0;
        _frame.IsVisible = valid;
        _rotateHandle.IsVisible = valid;
        _originHandle.IsVisible = valid;
        for (int i = 0; i < 4; i++)
            _corners[i].IsVisible = valid;
        if (!valid)
            return;

        var tl = new Point(0, 0).Transform(localToOverlay);
        var tr = new Point(size.Width, 0).Transform(localToOverlay);
        var br = new Point(size.Width, size.Height).Transform(localToOverlay);
        var bl = new Point(0, size.Height).Transform(localToOverlay);
        var topMid = new Point(size.Width / 2, 0).Transform(localToOverlay);
        var bottomMid = new Point(size.Width / 2, size.Height).Transform(localToOverlay);
        var origin = new Point(state.OriginX * size.Width, state.OriginY * size.Height).Transform(localToOverlay);

        var outward = topMid - bottomMid;
        var len = double.Hypot(outward.X, outward.Y);
        var unitOut = len > 1e-3 ? new Vector(outward.X / len, outward.Y / len) : new Vector(0, -1);
        var rotatePos = topMid + unitOut * RotateStemLength;

        if (_originDragging) {
            int k = 0;
            for (int iy = 0; iy < 3; iy++) {
                for (int ix = 0; ix < 3; ix++)
                    _snapGridPoints[k++] = new Point(ix * 0.5 * size.Width, iy * 0.5 * size.Height).Transform(localToOverlay);
            }
        }

        _frame.Update(tl, tr, br, bl, topMid, rotatePos, origin, _rotating,
            _originDragging ? _snapGridPoints : null, _snappedGridIndex);

        Place(_corners[0], tl, CornerHitSize);
        Place(_corners[1], tr, CornerHitSize);
        Place(_corners[2], br, CornerHitSize);
        Place(_corners[3], bl, CornerHitSize);
        Place(_rotateHandle, rotatePos, RotateHitSize);
        Place(_originHandle, origin, OriginHitSize);
    }

    static void Place(Control handle, Point center, double size) {
        SetLeft(handle, center.X - size / 2);
        SetTop(handle, center.Y - size / 2);
    }

    void ShowReadout(string text, Point pointer) {
        _readoutText.Text = text;
        _readout.Measure(Size.Infinity);
        var width = Math.Max(_readout.MinWidth, _readout.DesiredSize.Width);
        SetLeft(_readout, Math.Clamp(pointer.X - width / 2, 0, Math.Max(0, Width - width)));
        SetTop(_readout, pointer.Y > _readout.Height + 18 ? pointer.Y - _readout.Height - 18 : pointer.Y + 18);
        _readout.IsVisible = true;
    }

    static Matrix ComputeTransformMatrix(Size size, Snapshot s) {
        var ox = s.OriginX * size.Width;
        var oy = s.OriginY * size.Height;
        var sx = s.ScaleX * (s.FlipX ? -1 : 1);
        var sy = s.ScaleY * (s.FlipY ? -1 : 1);
        var rad = s.Rotation * Math.PI / 180.0;
        return Matrix.CreateTranslation(-ox, -oy)
            * Matrix.CreateScale(sx, sy)
            * Matrix.CreateRotation(rad)
            * Matrix.CreateTranslation(ox + s.OffsetX, oy + s.OffsetY);
    }

    IGizmoGesture? BeginGesture(GizmoPointer pointer) {
        var size = _context.TargetSize;
        if (size.Width <= 0 || size.Height <= 0)
            return null;

        var start = Snapshot.From(_target);
        var localToOverlay = _context.LocalToOverlay;
        var transform0 = ComputeTransformMatrix(size, start);
        if (!transform0.TryInvert(out var invTransform0))
            return null;
        var baseToOverlay = invTransform0 * localToOverlay;
        if (!baseToOverlay.TryInvert(out var overlayToBase))
            return null;

        if (Hit(_rotateHandle, pointer.Position))
            return new RotateGesture(this, size, start, baseToOverlay, overlayToBase, pointer.Position);

        if (Hit(_originHandle, pointer.Position) && localToOverlay.TryInvert(out var overlayToLocal))
            return new OriginGesture(this, size, start, baseToOverlay, overlayToLocal);

        for (int i = 0; i < 4; i++) {
            if (Hit(_corners[i], pointer.Position))
                return new ScaleGesture(this, size, start, baseToOverlay, overlayToBase, pointer.Position);
        }

        return null;
    }

    static bool Hit(Control handle, Point point) => handle.IsVisible && handle.Bounds.Contains(point);

    void ApplyPreview(Size size, Matrix baseToOverlay, Snapshot preview, string readout, Point pointer) {
        _runtime.Preview(preview.Rotation, preview.ScaleX, preview.ScaleY, preview.FlipX, preview.FlipY,
            preview.OffsetX, preview.OffsetY, preview.OriginX, preview.OriginY);
        UpdateVisuals(ComputeTransformMatrix(size, preview) * baseToOverlay, preview);
        ShowReadout(readout, pointer);
    }

    void EndGesture() {
        _dragging = false;
        _rotating = false;
        _originDragging = false;
        _snappedGridIndex = -1;
        _readout.IsVisible = false;
        _runtime.Update(_target);
        Refresh();
    }

    sealed class RotateGesture : IGizmoGesture {
        readonly TransformGizmo _gizmo;
        readonly Size _size;
        readonly Snapshot _start;
        readonly Matrix _baseToOverlay;
        readonly Matrix _overlayToBase;
        readonly Point _pivotBase;
        readonly double _startAngleRad;

        internal RotateGesture(TransformGizmo gizmo, Size size, Snapshot start, Matrix baseToOverlay, Matrix overlayToBase, Point startOverlay) {
            _gizmo = gizmo;
            _size = size;
            _start = start;
            _baseToOverlay = baseToOverlay;
            _overlayToBase = overlayToBase;
            _pivotBase = new Point(start.OriginX * size.Width + start.OffsetX, start.OriginY * size.Height + start.OffsetY);
            var startBase = startOverlay.Transform(overlayToBase);
            _startAngleRad = Math.Atan2(startBase.Y - _pivotBase.Y, startBase.X - _pivotBase.X);
            _gizmo._dragging = true;
            _gizmo._rotating = true;
        }

        double ComputeRotation(GizmoPointer pointer) {
            var currentBase = pointer.Position.Transform(_overlayToBase);
            var currentAngle = Math.Atan2(currentBase.Y - _pivotBase.Y, currentBase.X - _pivotBase.X);
            var deltaDeg = (currentAngle - _startAngleRad) * 180.0 / Math.PI;
            var angle = NormalizeAngle(_start.Rotation + deltaDeg);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift))
                angle = NormalizeAngle(Math.Round(angle / 15.0) * 15.0);
            return Math.Round(angle, 1);
        }

        public void Update(GizmoPointer pointer) {
            var angle = ComputeRotation(pointer);
            var preview = _start with { Rotation = angle };
            var label = pointer.Modifiers.HasFlag(KeyModifiers.Shift) ? $"旋转 {angle:0.#}° · 吸附" : $"旋转 {angle:0.#}°";
            _gizmo.ApplyPreview(_size, _baseToOverlay, preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var angle = ComputeRotation(pointer);
            if (Snapshot.From(_gizmo._target) == _start)
                _gizmo._target.Rotation = angle;
            _gizmo.EndGesture();
        }

        public void Cancel() => _gizmo.EndGesture();

        static double NormalizeAngle(double degrees) {
            degrees %= 360.0;
            if (degrees > 180.0)
                degrees -= 360.0;
            else if (degrees < -180.0)
                degrees += 360.0;
            return Math.Clamp(degrees, -TransformModifier.MaxRotation, TransformModifier.MaxRotation);
        }
    }

    sealed class ScaleGesture : IGizmoGesture {
        readonly TransformGizmo _gizmo;
        readonly Size _size;
        readonly Snapshot _start;
        readonly Matrix _baseToOverlay;
        readonly Matrix _overlayToBase;
        readonly Point _pivotBase;
        readonly Vector _startLocal;
        readonly double _startRadius;
        readonly double _cosNeg;
        readonly double _sinNeg;

        internal ScaleGesture(TransformGizmo gizmo, Size size, Snapshot start, Matrix baseToOverlay, Matrix overlayToBase, Point startOverlay) {
            _gizmo = gizmo;
            _size = size;
            _start = start;
            _baseToOverlay = baseToOverlay;
            _overlayToBase = overlayToBase;
            _pivotBase = new Point(start.OriginX * size.Width + start.OffsetX, start.OriginY * size.Height + start.OffsetY);
            var negRad = -start.Rotation * Math.PI / 180.0;
            _cosNeg = Math.Cos(negRad);
            _sinNeg = Math.Sin(negRad);
            _startLocal = ToUnrotatedLocal(startOverlay.Transform(overlayToBase));
            _startRadius = double.Hypot(_startLocal.X, _startLocal.Y);
            _gizmo._dragging = true;
        }

        Vector ToUnrotatedLocal(Point basePoint) {
            var dx = basePoint.X - _pivotBase.X;
            var dy = basePoint.Y - _pivotBase.Y;
            return new Vector(dx * _cosNeg - dy * _sinNeg, dx * _sinNeg + dy * _cosNeg);
        }

        (double ScaleX, double ScaleY) ComputeScale(GizmoPointer pointer) {
            var current = ToUnrotatedLocal(pointer.Position.Transform(_overlayToBase));
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) {
                var sx = Math.Abs(_startLocal.X) > 1 ? _start.ScaleX * (current.X / _startLocal.X) : _start.ScaleX;
                var sy = Math.Abs(_startLocal.Y) > 1 ? _start.ScaleY * (current.Y / _startLocal.Y) : _start.ScaleY;
                return (ClampScale(sx), ClampScale(sy));
            }
            if (_startRadius <= 1)
                return (_start.ScaleX, _start.ScaleY);
            var ratio = double.Hypot(current.X, current.Y) / _startRadius;
            return (ClampScale(_start.ScaleX * ratio), ClampScale(_start.ScaleY * ratio));
        }

        static double ClampScale(double value) =>
            double.IsFinite(value) ? Math.Round(Math.Clamp(value, TransformModifier.MinScale, TransformModifier.MaxScale), 2) : 1;

        public void Update(GizmoPointer pointer) {
            var (sx, sy) = ComputeScale(pointer);
            var preview = _start with { ScaleX = sx, ScaleY = sy };
            var label = Math.Abs(sx - sy) < 0.005 ? $"缩放 {sx:0.##}×" : $"缩放 {sx:0.##}× · {sy:0.##}×";
            _gizmo.ApplyPreview(_size, _baseToOverlay, preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var (sx, sy) = ComputeScale(pointer);
            if (Snapshot.From(_gizmo._target) == _start) {
                _gizmo._target.ScaleX = sx;
                _gizmo._target.ScaleY = sy;
            }
            _gizmo.EndGesture();
        }

        public void Cancel() => _gizmo.EndGesture();
    }

    sealed class OriginGesture : IGizmoGesture {
        readonly TransformGizmo _gizmo;
        readonly Size _size;
        readonly Snapshot _start;
        readonly Matrix _baseToOverlay;
        readonly Matrix _overlayToLocal;

        internal OriginGesture(TransformGizmo gizmo, Size size, Snapshot start, Matrix baseToOverlay, Matrix overlayToLocal) {
            _gizmo = gizmo;
            _size = size;
            _start = start;
            _baseToOverlay = baseToOverlay;
            _overlayToLocal = overlayToLocal;
            _gizmo._dragging = true;
            _gizmo._originDragging = true;
            _gizmo._snappedGridIndex = -1;
        }

        (double OriginX, double OriginY, int SnapIndex) ComputeOrigin(GizmoPointer pointer) {
            var local = pointer.Position.Transform(_overlayToLocal);
            var ox = Math.Clamp(local.X / _size.Width, 0, 1);
            var oy = Math.Clamp(local.Y / _size.Height, 0, 1);
            int snapIndex = -1;
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) {
                var ix = SnapIndex(ox);
                var iy = SnapIndex(oy);
                ox = ix * 0.5;
                oy = iy * 0.5;
                snapIndex = iy * 3 + ix;
            }
            return (Math.Round(ox, 2), Math.Round(oy, 2), snapIndex);
        }

        static int SnapIndex(double value) => value < 0.25 ? 0 : value > 0.75 ? 2 : 1;

        public void Update(GizmoPointer pointer) {
            var (ox, oy, snapIndex) = ComputeOrigin(pointer);
            _gizmo._snappedGridIndex = snapIndex;
            var preview = _start with { OriginX = ox, OriginY = oy };
            var label = snapIndex >= 0 ? $"中心 {ox * 100:0}% · {oy * 100:0}% · 吸附" : $"中心 {ox * 100:0}% · {oy * 100:0}%";
            _gizmo.ApplyPreview(_size, _baseToOverlay, preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var (ox, oy, _) = ComputeOrigin(pointer);
            if (Snapshot.From(_gizmo._target) == _start) {
                _gizmo._target.OriginX = ox;
                _gizmo._target.OriginY = oy;
            }
            _gizmo.EndGesture();
        }

        public void Cancel() => _gizmo.EndGesture();
    }

    sealed class FrameOverlay : Control {
        readonly Pen _contrast = new(MediaBrushes.White, 3);
        readonly Pen _line;
        readonly Pen _dash;
        readonly Pen _guide;
        readonly Pen _snapRing = new(MediaBrushes.White, 1.5);
        readonly IBrush _accent;
        Point _tl, _tr, _br, _bl, _topMid, _rotatePos, _origin;
        bool _showRotateGuide;
        Point[]? _snapGrid;
        int _snappedIndex = -1;

        internal FrameOverlay(IBrush accent) {
            _accent = accent;
            _line = new Pen(accent, 1.5);
            _dash = new Pen(accent, 1.5, DashStyle.Dash);
            _guide = new Pen(accent, 1.25, DashStyle.Dot);
        }

        internal void Update(Point tl, Point tr, Point br, Point bl, Point topMid, Point rotatePos,
            Point origin, bool showRotateGuide, Point[]? snapGrid, int snappedIndex) {
            _tl = tl;
            _tr = tr;
            _br = br;
            _bl = bl;
            _topMid = topMid;
            _rotatePos = rotatePos;
            _origin = origin;
            _showRotateGuide = showRotateGuide;
            _snapGrid = snapGrid;
            _snappedIndex = snappedIndex;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            DrawSegment(context, _tl, _tr, _dash);
            DrawSegment(context, _tr, _br, _dash);
            DrawSegment(context, _br, _bl, _dash);
            DrawSegment(context, _bl, _tl, _dash);
            if (_showRotateGuide)
                DrawSegment(context, _origin, _rotatePos, _guide);
            DrawSegment(context, _topMid, _rotatePos, _line);
            if (_snapGrid is { Length: 9 } grid) {
                for (int i = 0; i < grid.Length; i++) {
                    bool snapped = i == _snappedIndex;
                    if (snapped) {
                        context.DrawEllipse(_accent, _snapRing, grid[i], 4.5, 4.5);
                    } else {
                        using (context.PushOpacity(0.55))
                            context.DrawEllipse(_accent, _snapRing, grid[i], 2.5, 2.5);
                    }
                }
            }
        }

        void DrawSegment(DrawingContext context, Point a, Point b, Pen pen) {
            context.DrawLine(_contrast, a, b);
            context.DrawLine(pen, a, b);
        }
    }

    sealed class OriginGlyph : Control {
        readonly Pen _outer = new(MediaBrushes.White, 3);
        readonly Pen _inner;
        readonly IBrush _accent;

        internal OriginGlyph(IBrush accent) {
            _accent = accent;
            _inner = new Pen(accent, 1.5);
        }

        public override void Render(DrawingContext context) {
            var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
            const double r = 5;
            context.DrawLine(_outer, new Point(center.X - 7, center.Y), new Point(center.X + 7, center.Y));
            context.DrawLine(_outer, new Point(center.X, center.Y - 7), new Point(center.X, center.Y + 7));
            context.DrawEllipse(MediaBrushes.White, _outer, center, r, r);
            context.DrawLine(_inner, new Point(center.X - 7, center.Y), new Point(center.X + 7, center.Y));
            context.DrawLine(_inner, new Point(center.X, center.Y - 7), new Point(center.X, center.Y + 7));
            context.DrawEllipse(_accent, null, center, 2.2, 2.2);
        }
    }
}
