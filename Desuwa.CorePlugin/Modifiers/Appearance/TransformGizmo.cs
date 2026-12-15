using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Properties;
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

    // Only mounted gizmos in the same scene share previews. Each mirror resolves its own geometry.
    internal sealed class Previews {
        internal event Action<TransformModifier, TransformPose?>? Changed;
        internal void Set(TransformModifier target, TransformPose? state) => Changed?.Invoke(target, state);
    }

    Point _pressPosition;
    PropertyFrame _pressTime;
    TransformPose _pressAuthored;
    TransformPose AtPress => TransformPose.From(_target, _pressTime);

    TransformModifier _target = null!;
    TransformRuntime _runtime = null!;
    Previews _previews = null!;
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
        context.ReplacesSelectionOutline = true;
        context.BeginGesture = BeginGesture;
        context.KeyPressed = OnKeyPressed;
        context.GeometryChanged += Refresh;
        _previews = (Previews)context.Element.Services.GetService(typeof(Previews))!;
        _previews.Changed += OnPreview;
        Refresh();
    }

    public void Unmount() {
        if (_context == null)
            return;
        _previews.Changed -= OnPreview;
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
        var frame = _context.Element.Day.Current;
        if (dx != 0)
            Nudge(_target.OffsetX, dx);
        if (dy != 0)
            Nudge(_target.OffsetY, dy);

        void Nudge(NumberProperty axis, double delta) =>
            axis.Edit(frame, Math.Clamp(frame[axis] + delta, axis.Minimum, axis.Maximum));
        return true;
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    void OnPreview(TransformModifier target, TransformPose? state) {
        if (target == _target)
            _runtime.Preview(state);
    }

    void Refresh() {
        Width = _context.OverlaySize.Width;
        Height = _context.OverlaySize.Height;
        _frame.Width = Width;
        _frame.Height = Height;
        UpdateVisuals(_context.LocalToOverlay);
    }

    void UpdateVisuals(Matrix localToOverlay) {
        var size = _context.TargetSize;
        bool valid = size.Width > 0 && size.Height > 0;
        _frame.IsVisible = valid;
        // A handle must not preview a value it cannot commit into a driven axis.
        _rotateHandle.IsVisible = valid && _target.Rotation.Expression == null;
        _originHandle.IsVisible = valid && _target.OriginX.Expression == null && _target.OriginY.Expression == null;
        bool scaleWritable = valid && _target.ScaleX.Expression == null && _target.ScaleY.Expression == null;
        for (int i = 0; i < 4; i++)
            _corners[i].IsVisible = scaleWritable;
        if (!valid)
            return;

        var tl = new Point(0, 0).Transform(localToOverlay);
        var tr = new Point(size.Width, 0).Transform(localToOverlay);
        var br = new Point(size.Width, size.Height).Transform(localToOverlay);
        var bl = new Point(0, size.Height).Transform(localToOverlay);
        var topMid = new Point(size.Width / 2, 0).Transform(localToOverlay);
        var bottomMid = new Point(size.Width / 2, size.Height).Transform(localToOverlay);
        var origin = _runtime.RenderTransformOrigin.ToPixels(size).Transform(localToOverlay);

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
            _originDragging ? _snapGridPoints : null);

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

    IGizmoGesture? BeginGesture(GizmoPointer pointer) {
        var size = _context.TargetSize;
        if (size.Width <= 0 || size.Height <= 0)
            return null;

        _pressPosition = pointer.Position;
        _pressTime = _context.Element.Day.Current;
        _pressAuthored = AtPress;
        var start = TransformPose.From(_target, _context.Element.Expressions.Frame);
        var localToOverlay = _context.LocalToOverlay;
        var origin = Matrix.CreateTranslation(_runtime.RenderTransformOrigin.ToPixels(size));
        var transform0 = -origin * _runtime.RenderTransform!.Value * origin;
        if (!transform0.TryInvert(out var invTransform0))
            return null;
        var baseToOverlay = invTransform0 * localToOverlay;
        if (!baseToOverlay.TryInvert(out var overlayToBase))
            return null;

        if (Hit(_rotateHandle, pointer.Position))
            return new RotateGesture(this, size, start, overlayToBase, pointer.Position);

        if (Hit(_originHandle, pointer.Position) && localToOverlay.TryInvert(out var overlayToLocal))
            return new OriginGesture(this, size, start, overlayToLocal);

        for (int i = 0; i < 4; i++) {
            if (Hit(_corners[i], pointer.Position))
                return new ScaleGesture(this, size, start, overlayToBase, pointer.Position);
        }

        return null;
    }

    static bool Hit(Control handle, Point point) => handle.IsVisible && handle.Bounds.Contains(point);

    bool ShouldCommit(GizmoPointer pointer) =>
        pointer.Position != _pressPosition && AtPress == _pressAuthored;

    // A sampled axis can have more precision than the handle. Don't round an
    // untouched axis into a new key when the other axis moves.
    static double RoundEdit(double start, double value, int digits) {
        double rounded = Math.Round(value, digits);
        return rounded == Math.Round(start, digits) ? start : rounded;
    }

    void ApplyPreview(TransformPose preview, string readout, Point pointer) {
        _previews.Set(_target, preview);
        ShowReadout(readout, pointer);
    }

    void EndGesture() {
        _dragging = false;
        _rotating = false;
        _originDragging = false;
        _readout.IsVisible = false;
        _previews.Set(_target, null);
        Refresh();
    }

    sealed class RotateGesture : IGizmoGesture {
        readonly TransformGizmo _gizmo;
        readonly TransformPose _start;
        readonly Matrix _overlayToBase;
        readonly Point _pivotBase;
        readonly double _startAngleRad;

        internal RotateGesture(TransformGizmo gizmo, Size size, TransformPose start, Matrix overlayToBase, Point startOverlay) {
            _gizmo = gizmo;
            _start = start;
            _overlayToBase = overlayToBase;
            _pivotBase = new Point(start.OriginX * size.Width + start.OffsetX, start.OriginY * size.Height + start.OffsetY);
            var startBase = startOverlay.Transform(overlayToBase);
            _startAngleRad = Math.Atan2(startBase.Y - _pivotBase.Y, startBase.X - _pivotBase.X);
            _gizmo._dragging = true;
            _gizmo._rotating = true;
            _gizmo.Refresh();
        }

        double ComputeRotation(GizmoPointer pointer) {
            var currentBase = pointer.Position.Transform(_overlayToBase);
            var currentAngle = Math.Atan2(currentBase.Y - _pivotBase.Y, currentBase.X - _pivotBase.X);
            var deltaDeg = (currentAngle - _startAngleRad) * 180.0 / Math.PI;
            var angle = NormalizeAngle(_start.Rotation + deltaDeg);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift))
                return NormalizeAngle(Math.Round(angle / 15.0) * 15.0);
            return RoundEdit(_start.Rotation, angle, 1);
        }

        public void Update(GizmoPointer pointer) {
            var angle = ComputeRotation(pointer);
            var preview = _start with { Rotation = angle };
            var label = pointer.Modifiers.HasFlag(KeyModifiers.Shift) ? $"旋转 {angle:0.#}° · 吸附" : $"旋转 {angle:0.#}°";
            _gizmo.ApplyPreview(preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var angle = ComputeRotation(pointer);
            if (_gizmo.ShouldCommit(pointer))
                _gizmo._target.Rotation.Edit(_gizmo._pressTime, angle);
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
        readonly TransformPose _start;
        readonly Matrix _overlayToBase;
        readonly Point _pivotBase;
        readonly Vector _startLocal;
        readonly double _startRadius;
        readonly double _cosNeg;
        readonly double _sinNeg;

        internal ScaleGesture(TransformGizmo gizmo, Size size, TransformPose start, Matrix overlayToBase, Point startOverlay) {
            _gizmo = gizmo;
            _start = start;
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
                return (ClampScale(_start.ScaleX, sx), ClampScale(_start.ScaleY, sy));
            }
            if (_startRadius <= 1)
                return (_start.ScaleX, _start.ScaleY);
            var ratio = double.Hypot(current.X, current.Y) / _startRadius;
            return (ClampScale(_start.ScaleX, _start.ScaleX * ratio), ClampScale(_start.ScaleY, _start.ScaleY * ratio));
        }

        static double ClampScale(double start, double value) =>
            RoundEdit(start, Math.Clamp(value, TransformModifier.MinScale, TransformModifier.MaxScale), 2);

        public void Update(GizmoPointer pointer) {
            var (sx, sy) = ComputeScale(pointer);
            var preview = _start with { ScaleX = sx, ScaleY = sy };
            var label = Math.Abs(sx - sy) < 0.005 ? $"缩放 {sx:0.##}×" : $"缩放 {sx:0.##}× · {sy:0.##}×";
            _gizmo.ApplyPreview(preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var (sx, sy) = ComputeScale(pointer);
            if (_gizmo.ShouldCommit(pointer)) {
                _gizmo._target.ScaleX.Edit(_gizmo._pressTime, sx);
                _gizmo._target.ScaleY.Edit(_gizmo._pressTime, sy);
            }
            _gizmo.EndGesture();
        }

        public void Cancel() => _gizmo.EndGesture();
    }

    sealed class OriginGesture : IGizmoGesture {
        readonly TransformGizmo _gizmo;
        readonly Size _size;
        readonly TransformPose _start;
        readonly Matrix _overlayToLocal;
        readonly Point _startLocal;

        internal OriginGesture(TransformGizmo gizmo, Size size, TransformPose start, Matrix overlayToLocal) {
            _gizmo = gizmo;
            _size = size;
            _start = start;
            _overlayToLocal = overlayToLocal;
            _startLocal = gizmo._pressPosition.Transform(overlayToLocal);
            _gizmo._dragging = true;
            _gizmo._originDragging = true;
            _gizmo.Refresh();
        }

        (double OriginX, double OriginY, int SnapIndex) ComputeOrigin(GizmoPointer pointer) {
            var delta = pointer.Position.Transform(_overlayToLocal) - _startLocal;
            var ox = Math.Clamp(_start.OriginX + delta.X / _size.Width, 0, 1);
            var oy = Math.Clamp(_start.OriginY + delta.Y / _size.Height, 0, 1);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) {
                var ix = SnapIndex(ox);
                var iy = SnapIndex(oy);
                return (ix * 0.5, iy * 0.5, iy * 3 + ix);
            }
            return (RoundEdit(_start.OriginX, ox, 2), RoundEdit(_start.OriginY, oy, 2), -1);
        }

        static int SnapIndex(double value) => value < 0.25 ? 0 : value > 0.75 ? 2 : 1;

        public void Update(GizmoPointer pointer) {
            var (ox, oy, snapIndex) = ComputeOrigin(pointer);
            _gizmo._frame.SetSnapIndex(snapIndex);
            var preview = _start with { OriginX = ox, OriginY = oy };
            var label = snapIndex >= 0 ? $"中心 {ox * 100:0}% · {oy * 100:0}% · 吸附" : $"中心 {ox * 100:0}% · {oy * 100:0}%";
            _gizmo.ApplyPreview(preview, label, pointer.Position);
        }

        public void Complete(GizmoPointer pointer) {
            var (ox, oy, _) = ComputeOrigin(pointer);
            if (_gizmo.ShouldCommit(pointer)) {
                _gizmo._target.OriginX.Edit(_gizmo._pressTime, ox);
                _gizmo._target.OriginY.Edit(_gizmo._pressTime, oy);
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
            Point origin, bool showRotateGuide, Point[]? snapGrid) {
            _tl = tl;
            _tr = tr;
            _br = br;
            _bl = bl;
            _topMid = topMid;
            _rotatePos = rotatePos;
            _origin = origin;
            _showRotateGuide = showRotateGuide;
            _snapGrid = snapGrid;
            if (snapGrid == null)
                _snappedIndex = -1;
            InvalidateVisual();
        }

        // Shift can change the guide without moving the pivot.
        internal void SetSnapIndex(int index) {
            if (_snappedIndex == index)
                return;
            _snappedIndex = index;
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
