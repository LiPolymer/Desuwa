using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using MediaBrushes = Avalonia.Media.Brushes;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal sealed class SizeGizmo : Canvas, IGizmo<SizeModifier> {
    const double HitSize = 20;
    const double CornerGripSize = 10;
    const double EdgeGripLong = 16;
    const double EdgeGripShort = 6;
    const double MinGripSpread = 12;
    const double ReadoutClearance = 24;
    const double GuideApproachThreshold = 24;
    const double DoubleClickMs = 400;
    const double DoubleClickDistance = 6;
    const double DragMoveThreshold = 2;

    static readonly (int X, int Y, StandardCursorType Cursor, string Name)[] Grips = [
        (-1, -1, StandardCursorType.TopLeftCorner, "左上角调整尺寸"),
        (0, -1, StandardCursorType.SizeNorthSouth, "上边调整高度"),
        (1, -1, StandardCursorType.TopRightCorner, "右上角调整尺寸"),
        (1, 0, StandardCursorType.SizeWestEast, "右边调整宽度"),
        (1, 1, StandardCursorType.BottomRightCorner, "右下角调整尺寸"),
        (0, 1, StandardCursorType.SizeNorthSouth, "下边调整高度"),
        (-1, 1, StandardCursorType.BottomLeftCorner, "左下角调整尺寸"),
        (-1, 0, StandardCursorType.SizeWestEast, "左边调整宽度")
    ];

    static readonly BoxShadows RestShadow = new(new BoxShadow { Blur = 4, OffsetY = 1, Color = Color.FromArgb(64, 0, 0, 0) });
    static readonly BoxShadows HoverShadow = new(new BoxShadow { Blur = 8, Spread = 1, OffsetY = 1, Color = Color.FromArgb(88, 0, 0, 0) });
    static readonly BoxShadows ReadoutShadow = new(new BoxShadow { Blur = 10, OffsetY = 2, Color = Color.FromArgb(44, 0, 0, 0) });
    static readonly ScaleTransform HoverScale = new(1.15, 1.15);

    readonly record struct Snapshot(double? Width, double? Height, double? MinWidth, double? MaxWidth, double? MinHeight, double? MaxHeight) {
        internal static Snapshot From(SizeModifier m) => new(m.Width, m.Height, m.MinWidth, m.MaxWidth, m.MinHeight, m.MaxHeight);
    }

    readonly record struct ConstraintGuide(Point Start, Point End, bool IsHit);

    SizeModifier _target = null!;
    SizeRuntime _runtime = null!;
    GizmoContext _context = null!;
    IBrush _accent = null!;
    FrameOverlay _frame = null!;
    readonly Border[] _handles = new Border[Grips.Length];
    readonly Border[] _grips = new Border[Grips.Length];
    readonly Cursor[] _cursors = new Cursor[Grips.Length];
    readonly TextBlock _readoutText = new() {
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false,
        IsHitTestVisible = false,
        MinWidth = 96,
        Height = 28,
        Padding = new Thickness(10, 0),
        CornerRadius = new CornerRadius(5),
        BorderThickness = new Thickness(1),
        BoxShadow = ReadoutShadow,
        ZIndex = 100
    };
    readonly List<ConstraintGuide> _guides = [];

    Drag? _activeDrag;
    bool _dragging;
    int _activeHandle = -1;
    int _hoveredHandle = -1;
    int _lastClickHandle = -1;
    long _lastClickTimestamp;
    Point _lastClickPosition;

    public void Mount(SizeModifier target, GizmoContext context) {
        if (context.Host.GetRuntime(target) is not SizeRuntime runtime)
            return;
        _target = target;
        _runtime = runtime;
        _context = context;
        _accent = Brush("AccentFillColorDefaultBrush", MediaBrushes.DodgerBlue);

        _frame = new FrameOverlay(_accent) { IsHitTestVisible = false, ZIndex = 0 };
        Children.Add(_frame);

        for (int i = 0; i < Grips.Length; i++) {
            var grip = Grips[i];
            bool isCorner = grip.X != 0 && grip.Y != 0;
            bool isHorizontalEdge = grip.Y == 0;
            var inner = new Border {
                Width = isCorner ? CornerGripSize : (isHorizontalEdge ? EdgeGripShort : EdgeGripLong),
                Height = isCorner ? CornerGripSize : (isHorizontalEdge ? EdgeGripLong : EdgeGripShort),
                CornerRadius = new CornerRadius(isCorner ? 2.5 : 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = MediaBrushes.White,
                BorderBrush = _accent,
                BorderThickness = new Thickness(1.5),
                BoxShadow = RestShadow,
                RenderTransformOrigin = RelativePoint.Center
            };
            var cursor = new Cursor(grip.Cursor);
            var handle = new Border {
                Width = HitSize,
                Height = HitSize,
                Background = MediaBrushes.Transparent,
                Cursor = cursor,
                Child = inner,
                Tag = i,
                ZIndex = 10
            };
            handle.PointerEntered += OnHandlePointerEntered;
            handle.PointerExited += OnHandlePointerExited;
            AutomationProperties.SetName(handle, grip.Name);
            ToolTip.SetTip(handle, isCorner
                ? "拖动调整宽高（按住 Shift 等比，双击恢复自动）"
                : isHorizontalEdge
                    ? "拖动调整宽度（双击恢复自动）"
                    : "拖动调整高度（双击恢复自动）");
            _handles[i] = handle;
            _grips[i] = inner;
            _cursors[i] = cursor;
            Children.Add(handle);
        }

        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", MediaBrushes.White);
        _readout.BorderBrush = _accent;
        _readoutText.Foreground = Brush("TextFillColorPrimaryBrush", MediaBrushes.Black);
        _readout.Child = _readoutText;
        Children.Add(_readout);

        context.Visual = this;
        context.BeginGesture = BeginGesture;
        context.GeometryChanged += Refresh;
        runtime.LayoutUpdated += OnLayoutUpdated;
        target.PropertyChanged += OnTargetChanged;
        Refresh();
    }

    public void Unmount() {
        if (_context == null)
            return;
        _target.PropertyChanged -= OnTargetChanged;
        _runtime.LayoutUpdated -= OnLayoutUpdated;
        _context.GeometryChanged -= Refresh;
        _context.BeginGesture = null;
        _context.Visual = null;
        for (int i = 0; i < _handles.Length; i++) {
            if (_handles[i] is { } handle) {
                handle.PointerEntered -= OnHandlePointerEntered;
                handle.PointerExited -= OnHandlePointerExited;
                handle.Cursor = null;
            }
            _cursors[i]?.Dispose();
        }
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    void OnHandlePointerEntered(object? sender, PointerEventArgs e) {
        if (sender is not Border { Tag: int index })
            return;
        _hoveredHandle = index;
        ApplyHandleStyle(index, highlighted: true);
        if (!_dragging) {
            var size = _context.TargetSize;
            if (size.Width > 0 && size.Height > 0) {
                var bounds = new Rect(size).TransformToAABB(_context.LocalToOverlay);
                ShowReadout(FormatReadout(_target.Width, _target.Height, keepAspect: false, hitMin: false, hitMax: false), bounds, preferBottom: Grips[index].Y > 0);
            }
        }
    }

    void OnHandlePointerExited(object? sender, PointerEventArgs e) {
        if (sender is not Border { Tag: int index })
            return;
        if (_hoveredHandle == index)
            _hoveredHandle = -1;
        if (!_dragging || _activeHandle != index)
            ApplyHandleStyle(index, highlighted: false);
        if (!_dragging)
            _readout.IsVisible = false;
    }

    void ApplyHandleStyle(int index, bool highlighted) {
        var grip = _grips[index];
        if (highlighted) {
            grip.Background = _accent;
            grip.BorderBrush = MediaBrushes.White;
            grip.BoxShadow = HoverShadow;
            grip.RenderTransform = HoverScale;
        } else {
            grip.Background = MediaBrushes.White;
            grip.BorderBrush = _accent;
            grip.BoxShadow = RestShadow;
            grip.RenderTransform = null;
        }
    }

    void OnTargetChanged(object? sender, PropertyChangedEventArgs e) {
        if (!_dragging)
            Refresh();
    }

    void OnLayoutUpdated(object? sender, EventArgs e) => Refresh();

    void Refresh() {
        var overlaySize = _context.OverlaySize;
        Width = overlaySize.Width;
        Height = overlaySize.Height;
        _frame.Width = overlaySize.Width;
        _frame.Height = overlaySize.Height;

        var size = _context.TargetSize;
        bool valid = size.Width > 0 && size.Height > 0;
        _frame.IsVisible = valid;
        for (int i = 0; i < _handles.Length; i++) {
            _handles[i].IsVisible = valid;
            _handles[i].Opacity = _dragging && i != _activeHandle ? 0.25 : 1.0;
        }
        if (!valid)
            return;

        var matrix = _context.LocalToOverlay;
        _activeDrag?.BuildGuides(size, matrix, _guides);
        var tl = new Point(0, 0).Transform(matrix);
        var tr = new Point(size.Width, 0).Transform(matrix);
        var br = new Point(size.Width, size.Height).Transform(matrix);
        var bl = new Point(0, size.Height).Transform(matrix);
        _frame.Update(tl, tr, br, bl, _guides);

        var center = _context.ToOverlay(new Point(size.Width / 2, size.Height / 2));
        var x = Reach(new Vector(matrix.M11, matrix.M12), size.Width);
        var y = Reach(new Vector(matrix.M21, matrix.M22), size.Height);
        for (int i = 0; i < Grips.Length; i++) {
            var grip = Grips[i];
            var position = center + x * grip.X + y * grip.Y;
            SetLeft(_handles[i], position.X - HitSize / 2);
            SetTop(_handles[i], position.Y - HitSize / 2);
        }

        if (_activeDrag is { ReadoutLabel: { } label } drag) {
            var bounds = new Rect(size).TransformToAABB(matrix);
            ShowReadout(label, bounds, drag.PreferBottom);
        }
    }

    static Vector Reach(Vector axis, double length) {
        var scale = axis.Length;
        return scale == 0 ? default : axis * Math.Max(length / 2, MinGripSpread / scale);
    }

    IGizmoGesture? BeginGesture(GizmoPointer pointer) {
        var size = _context.TargetSize;
        if (size.Width <= 0 || size.Height <= 0)
            return null;
        if (!_context.LocalToOverlay.TryInvert(out var overlayToLocal))
            return null;

        for (int i = Grips.Length - 1; i >= 0; i--) {
            var handle = _handles[i];
            if (!handle.IsVisible || !handle.Bounds.Contains(pointer.Position))
                continue;

            var grip = Grips[i];
            long now = Stopwatch.GetTimestamp();
            if (_lastClickHandle == i &&
                Stopwatch.GetElapsedTime(_lastClickTimestamp, now).TotalMilliseconds <= DoubleClickMs &&
                Point.Distance(_lastClickPosition, pointer.Position) <= DoubleClickDistance) {
                _lastClickHandle = -1;
                ResetToAuto(grip.X != 0, grip.Y != 0);
                return null;
            }
            _lastClickHandle = i;
            _lastClickTimestamp = now;
            _lastClickPosition = pointer.Position;

            return new Drag(this, i, grip.X, grip.Y, size, overlayToLocal, pointer.Position);
        }

        return null;
    }

    void ResetToAuto(bool clearWidth, bool clearHeight) {
        if (clearWidth && _target.Width.HasValue)
            _target.Width = null;
        if (clearHeight && _target.Height.HasValue)
            _target.Height = null;
        _readout.IsVisible = false;
        Refresh();
    }

    void ShowReadout(string text, Rect elementBounds, bool preferBottom) {
        _readoutText.Text = text;
        _readout.Measure(Size.Infinity);
        var pillWidth = Math.Max(_readout.MinWidth, _readout.DesiredSize.Width);
        var pillHeight = _readout.Height;
        var overlayWidth = Width;
        var overlayHeight = Height;

        double left = Math.Clamp(elementBounds.Center.X - pillWidth / 2, 4, Math.Max(4, overlayWidth - pillWidth - 4));
        double aboveTop = elementBounds.Top - pillHeight - ReadoutClearance;
        double belowTop = elementBounds.Bottom + ReadoutClearance;
        bool aboveFits = aboveTop >= 4;
        bool belowFits = belowTop + pillHeight <= overlayHeight - 4;

        double top;
        if (preferBottom)
            top = belowFits ? belowTop : aboveFits ? aboveTop : FallbackReadoutTop(elementBounds, pillWidth, pillHeight, overlayWidth, overlayHeight, ref left);
        else
            top = aboveFits ? aboveTop : belowFits ? belowTop : FallbackReadoutTop(elementBounds, pillWidth, pillHeight, overlayWidth, overlayHeight, ref left);

        SetLeft(_readout, left);
        SetTop(_readout, top);
        _readout.IsVisible = true;
    }

    static double FallbackReadoutTop(Rect bounds, double pillWidth, double pillHeight, double overlayWidth, double overlayHeight, ref double left) {
        double leftSpace = bounds.Left - pillWidth - ReadoutClearance;
        double rightSpace = bounds.Right + ReadoutClearance;
        if (leftSpace >= 4) {
            left = leftSpace;
            return Math.Clamp(bounds.Center.Y - pillHeight / 2, 4, Math.Max(4, overlayHeight - pillHeight - 4));
        }
        if (rightSpace + pillWidth <= overlayWidth - 4) {
            left = rightSpace;
            return Math.Clamp(bounds.Center.Y - pillHeight / 2, 4, Math.Max(4, overlayHeight - pillHeight - 4));
        }
        return Math.Clamp(bounds.Top + 16, 4, Math.Max(4, overlayHeight - pillHeight - 4));
    }

    static string FormatReadout(double? width, double? height, bool keepAspect, bool hitMin, bool hitMax) {
        string wText = width is { } w ? $"W {w:0.#}" : "W 自动";
        string hText = height is { } h ? $"H {h:0.#}" : "H 自动";
        string body = width.HasValue && height.HasValue ? $"{wText} × {hText}" : $"{wText} · {hText}";
        if (keepAspect)
            body += " · [等比]";
        if (hitMin)
            body += " · [下限]";
        else if (hitMax)
            body += " · [上限]";
        return body;
    }

    void EndGesture() {
        int previousActive = _activeHandle;
        _activeDrag = null;
        _dragging = false;
        _activeHandle = -1;
        _guides.Clear();
        _readout.IsVisible = false;
        if (previousActive >= 0 && previousActive != _hoveredHandle)
            ApplyHandleStyle(previousActive, highlighted: false);
        _runtime.Update(_target);
        Refresh();
    }

    sealed class Drag : IGizmoGesture {
        readonly SizeGizmo _gizmo;
        readonly int _gx;
        readonly int _gy;
        readonly Size _startSize;
        readonly Snapshot _start;
        readonly Matrix _overlayToLocal0;
        readonly Point _startLocal;
        readonly Point _originOverlay;
        bool _hasMoved;
        double _lastW, _lastH, _minW, _maxW, _minH, _maxH;
        bool _hitMinW, _hitMaxW, _hitMinH, _hitMaxH;
        bool _hasGuideState;

        internal string? ReadoutLabel { get; private set; }
        internal bool PreferBottom => _gy > 0;

        internal Drag(SizeGizmo gizmo, int handleIndex, int gx, int gy, Size startSize, Matrix overlayToLocal0, Point originOverlay) {
            _gizmo = gizmo;
            _gx = gx;
            _gy = gy;
            _startSize = startSize;
            _start = Snapshot.From(gizmo._target);
            _overlayToLocal0 = overlayToLocal0;
            _startLocal = originOverlay.Transform(overlayToLocal0);
            _originOverlay = originOverlay;
            _gizmo._activeDrag = this;
            _gizmo._dragging = true;
            _gizmo._activeHandle = handleIndex;
            _gizmo.ApplyHandleStyle(handleIndex, highlighted: true);
        }

        (double? Width, double? Height, bool KeepAspect, bool HitMin, bool HitMax) Compute(GizmoPointer pointer) {
            var delta = pointer.Position.Transform(_overlayToLocal0) - _startLocal;
            double rawW = _startSize.Width + _gx * delta.X;
            double rawH = _startSize.Height + _gy * delta.Y;

            double minW = Math.Max(SizeModifier.MinDimension, _start.MinWidth ?? 0);
            double maxW = Math.Min(SizeModifier.MaxDimension, _start.MaxWidth is { } mw ? Math.Max(minW, mw) : SizeModifier.MaxDimension);
            double minH = Math.Max(SizeModifier.MinDimension, _start.MinHeight ?? 0);
            double maxH = Math.Min(SizeModifier.MaxDimension, _start.MaxHeight is { } mh ? Math.Max(minH, mh) : SizeModifier.MaxDimension);

            bool keepAspect = _gx != 0 && _gy != 0 &&
                pointer.Modifiers.HasFlag(KeyModifiers.Shift) &&
                _startSize.Width > 0 && _startSize.Height > 0;

            double nextW;
            double nextH;
            bool clampedMinScale = false;
            bool clampedMaxScale = false;
            if (keepAspect) {
                double scaleX = rawW / _startSize.Width;
                double scaleY = rawH / _startSize.Height;
                double scale = Math.Abs(scaleX - 1) >= Math.Abs(scaleY - 1) ? scaleX : scaleY;
                double minScale = Math.Max(minW / _startSize.Width, minH / _startSize.Height);
                double maxScale = Math.Min(maxW / _startSize.Width, maxH / _startSize.Height);
                double clampedScale = minScale <= maxScale ? Math.Clamp(scale, minScale, maxScale) : scale;
                clampedMinScale = minScale <= maxScale && scale <= minScale + 1e-4;
                clampedMaxScale = minScale <= maxScale && scale >= maxScale - 1e-4;
                nextW = Math.Clamp(_startSize.Width * clampedScale, minW, maxW);
                nextH = Math.Clamp(_startSize.Height * clampedScale, minH, maxH);
            } else {
                nextW = Math.Clamp(rawW, minW, maxW);
                nextH = Math.Clamp(rawH, minH, maxH);
            }

            nextW = Math.Round(nextW, 2);
            nextH = Math.Round(nextH, 2);

            const double eps = 0.05;
            bool hitMinW = _gx != 0 && _start.MinWidth.HasValue && Math.Abs(nextW - minW) < eps && (rawW <= minW + eps || clampedMinScale);
            bool hitMaxW = _gx != 0 && _start.MaxWidth.HasValue && Math.Abs(nextW - maxW) < eps && (rawW >= maxW - eps || clampedMaxScale);
            bool hitMinH = _gy != 0 && _start.MinHeight.HasValue && Math.Abs(nextH - minH) < eps && (rawH <= minH + eps || clampedMinScale);
            bool hitMaxH = _gy != 0 && _start.MaxHeight.HasValue && Math.Abs(nextH - maxH) < eps && (rawH >= maxH - eps || clampedMaxScale);

            _lastW = nextW;
            _lastH = nextH;
            _minW = minW;
            _maxW = maxW;
            _minH = minH;
            _maxH = maxH;
            _hitMinW = hitMinW;
            _hitMaxW = hitMaxW;
            _hitMinH = hitMinH;
            _hitMaxH = hitMaxH;
            _hasGuideState = true;

            double? resultW = _gx != 0 ? nextW : _start.Width;
            double? resultH = _gy != 0 ? nextH : _start.Height;
            return (resultW, resultH, keepAspect, hitMinW || hitMinH, hitMaxW || hitMaxH);
        }

        internal void BuildGuides(Size currentSize, Matrix matrix, List<ConstraintGuide> guides) {
            guides.Clear();
            if (!_hasGuideState)
                return;
            double curW = currentSize.Width > 0 ? currentSize.Width : _lastW;
            double curH = currentSize.Height > 0 ? currentSize.Height : _lastH;
            const double overhang = 12;

            if (_gx != 0) {
                if (_start.MinWidth.HasValue && (_hitMinW || Math.Abs(_lastW - _minW) <= GuideApproachThreshold)) {
                    double x = _gx > 0 ? _minW : curW - _minW;
                    guides.Add(new ConstraintGuide(new Point(x, -overhang).Transform(matrix), new Point(x, curH + overhang).Transform(matrix), _hitMinW));
                }
                if (_start.MaxWidth.HasValue && (_hitMaxW || Math.Abs(_maxW - _lastW) <= GuideApproachThreshold)) {
                    double x = _gx > 0 ? _maxW : curW - _maxW;
                    guides.Add(new ConstraintGuide(new Point(x, -overhang).Transform(matrix), new Point(x, curH + overhang).Transform(matrix), _hitMaxW));
                }
            }
            if (_gy != 0) {
                if (_start.MinHeight.HasValue && (_hitMinH || Math.Abs(_lastH - _minH) <= GuideApproachThreshold)) {
                    double y = _gy > 0 ? _minH : curH - _minH;
                    guides.Add(new ConstraintGuide(new Point(-overhang, y).Transform(matrix), new Point(curW + overhang, y).Transform(matrix), _hitMinH));
                }
                if (_start.MaxHeight.HasValue && (_hitMaxH || Math.Abs(_maxH - _lastH) <= GuideApproachThreshold)) {
                    double y = _gy > 0 ? _maxH : curH - _maxH;
                    guides.Add(new ConstraintGuide(new Point(-overhang, y).Transform(matrix), new Point(curW + overhang, y).Transform(matrix), _hitMaxH));
                }
            }
        }

        bool Moved(Point position) {
            if (!_hasMoved && Point.Distance(_originOverlay, position) >= DragMoveThreshold) {
                _hasMoved = true;
                _gizmo._lastClickHandle = -1;
            }
            return _hasMoved;
        }

        public void Update(GizmoPointer pointer) {
            if (!Moved(pointer.Position))
                return;
            var (w, h, keepAspect, hitMin, hitMax) = Compute(pointer);
            ReadoutLabel = FormatReadout(w, h, keepAspect, hitMin, hitMax);
            _gizmo._runtime.Preview(w, h);
            _gizmo.Refresh();
        }

        public void Complete(GizmoPointer pointer) {
            if (Moved(pointer.Position) && Snapshot.From(_gizmo._target) == _start) {
                var (w, h, _, _, _) = Compute(pointer);
                if (_gx != 0 && w != _start.Width)
                    _gizmo._target.Width = w;
                if (_gy != 0 && h != _start.Height)
                    _gizmo._target.Height = h;
            }
            _gizmo.EndGesture();
        }

        public void Cancel() {
            _gizmo._lastClickHandle = -1;
            _gizmo.EndGesture();
        }
    }

    sealed class FrameOverlay : Control {
        readonly Pen _contrast = new(new SolidColorBrush(Colors.White, 0.7), 2.5);
        readonly Pen _border;
        readonly Pen _guideContrast = new(new SolidColorBrush(Colors.White, 0.7), 2.5, DashStyle.Dash);
        readonly Pen _guideHit;
        readonly Pen _guideApproach;
        Point _tl, _tr, _br, _bl;
        IReadOnlyList<ConstraintGuide> _guides = [];

        internal FrameOverlay(IBrush accent) {
            _border = new Pen(accent, 1.25, DashStyle.Dash);
            _guideHit = new Pen(accent, 1.5, DashStyle.Dash);
            _guideApproach = new Pen(accent, 1.25, DashStyle.Dash);
        }

        internal void Update(Point tl, Point tr, Point br, Point bl, IReadOnlyList<ConstraintGuide> guides) {
            _tl = tl;
            _tr = tr;
            _br = br;
            _bl = bl;
            _guides = guides;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            DrawSegment(context, _tl, _tr, _contrast, _border);
            DrawSegment(context, _tr, _br, _contrast, _border);
            DrawSegment(context, _br, _bl, _contrast, _border);
            DrawSegment(context, _bl, _tl, _contrast, _border);

            for (int i = 0; i < _guides.Count; i++) {
                var g = _guides[i];
                if (g.IsHit) {
                    DrawSegment(context, g.Start, g.End, _guideContrast, _guideHit);
                } else {
                    using (context.PushOpacity(0.45))
                        DrawSegment(context, g.Start, g.End, _guideContrast, _guideApproach);
                }
            }
        }

        static void DrawSegment(DrawingContext context, Point a, Point b, Pen contrast, Pen pen) {
            context.DrawLine(contrast, a, b);
            context.DrawLine(pen, a, b);
        }
    }
}
