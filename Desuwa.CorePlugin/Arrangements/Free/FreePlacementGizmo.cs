using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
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
        if (context.Selection.Count == 1) {
            context.Visual = new ResizeHandles(target, context);
        } else {
            var accent = context.Host.TryFindResource("AccentFillColorDefaultBrush", out var resource) && resource is IBrush brush
                ? brush : Brushes.DodgerBlue;
            context.Visual = new DragFeedbackLayer(context, target.GetPlacement(context.Host.Context.Element), accent);
        }
        context.BeginGesture = pointer => {
            if (!context.ParentToOverlay.TryInvert(out _))
                return null;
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
            if (offset == default || !context.ParentToOverlay.TryInvert(out _))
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
            if (_context.Visual is IDisposable disposable)
                disposable.Dispose();
            _context.Visual = null;
            _context.BeginGesture = null;
            _context.KeyPressed = null;
            _context = null;
        }
    }

    sealed class Drag : IGizmoGesture {
        const double SnapThreshold = 6.0;
        const double DragThreshold = 3.0;
        bool _moving;

        readonly record struct Item(ElementHost Host, FreePlacement Placement, FreeSlot Start, Rect StartRect);
        readonly record struct SnapTarget(double Value, Rect ParentRect, bool IsCanvas);
        readonly record struct AxisSnap(double Delta, bool CentersSelection);

        readonly Item[] _items;
        readonly Point _origin;
        readonly MovementLimits _limits;
        readonly FreeCanvas _canvas;
        readonly GizmoContext _context;
        readonly Matrix _parentToOverlay;
        readonly ResizeHandles? _handles;
        readonly DragFeedbackLayer? _feedback;
        readonly Rect _selectionStartRect;
        readonly SnapTarget[] _xTargets;
        readonly SnapTarget[] _yTargets;
        readonly bool _isMultiSelect;

        public Drag(FreeArrangement arrangement, GizmoContext context, FreeCanvas canvas, Point point) {
            _canvas = canvas;
            _context = context;
            _parentToOverlay = context.ParentToOverlay;
            _handles = context.Visual as ResizeHandles;
            _feedback = _handles?.Feedback ?? context.Visual as DragFeedbackLayer;
            _limits = MovementLimits.For(context.Selection[0], context.OverlaySize, _parentToOverlay);
            _origin = point;
            _isMultiSelect = context.Selection.Count > 1;

            var movable = new List<Item>(context.Selection.Count);
            var canvasSize = canvas.Bounds.Size;
            Rect? unionStart = null;
            for (int i = 0; i < context.Selection.Count; i++) {
                var host = context.Selection[i];
                var placement = arrangement.GetPlacement(host.Context.Element);
                if (placement.IsFill)
                    continue;
                _limits.Include(host, placement);
                var startRect = placement.ResolveRect(canvasSize, host.Bounds.Size);
                movable.Add(new Item(host, placement, placement.Slot, startRect));
                unionStart = unionStart?.Union(startRect) ?? startRect;
            }
            _items = movable.ToArray();
            _selectionStartRect = unionStart ?? default;

            var xTargets = new List<SnapTarget>();
            var yTargets = new List<SnapTarget>();
            if (canvasSize.Width > 0 && canvasSize.Height > 0) {
                var canvasRect = new Rect(0, 0, canvasSize.Width, canvasSize.Height);
                xTargets.Add(new SnapTarget(0, canvasRect, true));
                xTargets.Add(new SnapTarget(canvasSize.Width / 2, canvasRect, true));
                xTargets.Add(new SnapTarget(canvasSize.Width, canvasRect, true));
                yTargets.Add(new SnapTarget(0, canvasRect, true));
                yTargets.Add(new SnapTarget(canvasSize.Height / 2, canvasRect, true));
                yTargets.Add(new SnapTarget(canvasSize.Height, canvasRect, true));
            }

            var selected = new HashSet<ElementHost>(context.Selection);
            foreach (var child in canvas.Children) {
                if (child is not ElementHost sibling || !sibling.IsVisible || !sibling.IsEffectivelyVisible || selected.Contains(sibling))
                    continue;
                var r = sibling.Bounds;
                if (r.Width <= 0 && r.Height <= 0)
                    continue;
                xTargets.Add(new SnapTarget(r.Left, r, false));
                xTargets.Add(new SnapTarget(r.Center.X, r, false));
                xTargets.Add(new SnapTarget(r.Right, r, false));
                yTargets.Add(new SnapTarget(r.Top, r, false));
                yTargets.Add(new SnapTarget(r.Center.Y, r, false));
                yTargets.Add(new SnapTarget(r.Bottom, r, false));
            }
            _xTargets = xTargets.ToArray();
            _yTargets = yTargets.ToArray();
        }

        (Vector Delta, bool CenterX, bool CenterY) ResolveDrag(GizmoPointer pointer, List<(Point Start, Point End)>? guides = null) {
            Vector rawOffset = pointer.Position - _origin;
            bool lockX = false, lockY = false;
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) {
                if (Math.Abs(rawOffset.X) >= Math.Abs(rawOffset.Y)) {
                    rawOffset = new Vector(rawOffset.X, 0);
                    lockY = true;
                } else {
                    rawOffset = new Vector(0, rawOffset.Y);
                    lockX = true;
                }
            }

            var delta = _limits.Constrain(rawOffset);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Alt))
                return (delta, false, false);

            var movedRect = new Rect(_selectionStartRect.Position + delta, _selectionStartRect.Size);
            double scaleX = new Vector(_parentToOverlay.M11, _parentToOverlay.M12).Length;
            double scaleY = new Vector(_parentToOverlay.M21, _parentToOverlay.M22).Length;

            var canvasSize = _canvas.Bounds.Size;
            var snapX = !lockX && scaleX > 0
                ? FindSnap([movedRect.Left, movedRect.Center.X, movedRect.Right], _xTargets, scaleX, canvasSize.Width / 2)
                : default;
            var snapY = !lockY && scaleY > 0
                ? FindSnap([movedRect.Top, movedRect.Center.Y, movedRect.Bottom], _yTargets, scaleY, canvasSize.Height / 2)
                : default;

            var snapped = delta + new Vector(snapX.Delta, snapY.Delta);
            delta = _limits.ConstrainParent(snapped);
            if (guides != null)
                AddGuides(guides, new Rect(_selectionStartRect.Position + delta, _selectionStartRect.Size), lockX, lockY, scaleX, scaleY);

            // A viewport constraint can undo a snap on just one axis.
            return (delta, snapX.CentersSelection && delta.X == snapped.X, snapY.CentersSelection && delta.Y == snapped.Y);
        }

        void AddGuides(List<(Point Start, Point End)> guides, Rect finalRect, bool lockX, bool lockY, double scaleX, double scaleY) {
            if (!lockX && scaleX > 0 && TryFindMatchedTarget([finalRect.Left, finalRect.Center.X, finalRect.Right], _xTargets, scaleX, out var matchedX)) {
                double minY = Math.Min(finalRect.Top, matchedX.ParentRect.Top) - (matchedX.IsCanvas ? 0 : 8);
                double maxY = Math.Max(finalRect.Bottom, matchedX.ParentRect.Bottom) + (matchedX.IsCanvas ? 0 : 8);
                guides.Add((ClampToOverlay(new Point(matchedX.Value, minY).Transform(_parentToOverlay)),
                            ClampToOverlay(new Point(matchedX.Value, maxY).Transform(_parentToOverlay))));
            }

            if (!lockY && scaleY > 0 && TryFindMatchedTarget([finalRect.Top, finalRect.Center.Y, finalRect.Bottom], _yTargets, scaleY, out var matchedY)) {
                double minX = Math.Min(finalRect.Left, matchedY.ParentRect.Left) - (matchedY.IsCanvas ? 0 : 8);
                double maxX = Math.Max(finalRect.Right, matchedY.ParentRect.Right) + (matchedY.IsCanvas ? 0 : 8);
                guides.Add((ClampToOverlay(new Point(minX, matchedY.Value).Transform(_parentToOverlay)),
                            ClampToOverlay(new Point(maxX, matchedY.Value).Transform(_parentToOverlay))));
            }
        }

        static AxisSnap FindSnap(ReadOnlySpan<double> probes, SnapTarget[] targets, double scale, double canvasCenter) {
            double bestDist = SnapThreshold;
            AxisSnap best = default;
            foreach (var target in targets) {
                for (int i = 0; i < probes.Length; i++) {
                    double diff = target.Value - probes[i];
                    double dist = Math.Abs(diff) * scale;
                    if (dist > bestDist)
                        continue;
                    // A sibling can share the same guide as the canvas center.
                    bool centered = i == 1 && target.IsCanvas && target.Value == canvasCenter;
                    best = new AxisSnap(diff, centered || (best.CentersSelection && best.Delta == diff));
                    bestDist = dist;
                }
            }
            return best;
        }

        static bool TryFindMatchedTarget(ReadOnlySpan<double> probes, SnapTarget[] targets, double scale, out SnapTarget matched) {
            double tolerance = 0.5 / scale;
            foreach (var target in targets) {
                for (int i = 0; i < probes.Length; i++) {
                    if (Math.Abs(target.Value - probes[i]) <= tolerance) {
                        matched = target;
                        return true;
                    }
                }
            }
            matched = default;
            return false;
        }

        Point ClampToOverlay(Point p) => new(
            Math.Clamp(p.X, 0, _context.OverlaySize.Width),
            Math.Clamp(p.Y, 0, _context.OverlaySize.Height));

        // Pressing an element also selects it. Clicks and double-clicks must never
        // snap a nearby edge, replace an anchor or hide the resize handles.
        bool BeginMove(Point position) {
            if (_moving)
                return true;
            Vector offset = position - _origin;
            if (offset.Length < DragThreshold)
                return false;
            _moving = true;
            _handles?.SetMoveDragActive(true);
            return true;
        }

        public void Update(GizmoPointer pointer) {
            if (!BeginMove(pointer.Position))
                return;
            // Keep the preview local. Other displays and saves see the last committed values.
            var guides = new List<(Point Start, Point End)>(2);
            var (delta, _, _) = ResolveDrag(pointer, guides);
            Rect? unionOverlay = null;
            foreach (var item in _items) {
                var rect = new Rect(item.StartRect.Position + delta, item.StartRect.Size);
                _canvas.SetPreview(item.Host, rect);
                var overlayRect = rect.TransformToAABB(_parentToOverlay);
                unionOverlay = unionOverlay?.Union(overlayRect) ?? overlayRect;
            }

            string readout = _isMultiSelect
                ? $"ΔX {FormatSigned(delta.X)} · ΔY {FormatSigned(delta.Y)}"
                : $"X {_items[0].StartRect.X + delta.X:0} · Y {_items[0].StartRect.Y + delta.Y:0}";
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift))
                readout += " · 轴锁";
            bool preferBelow = unionOverlay is { Height: > 160 } bounds && pointer.Position.Y > bounds.Center.Y;
            _feedback?.Show(guides, readout, unionOverlay, pointer.Position, preferBelow);
        }

        static string FormatSigned(double value) {
            double rounded = Math.Round(value);
            if (rounded == 0)
                return "0";
            return rounded > 0 ? $"+{rounded:0}" : $"{rounded:0}";
        }

        public void Complete(GizmoPointer pointer) {
            if (!BeginMove(pointer.Position))
                return;
            foreach (var item in _items) {
                if (item.Placement.Slot != item.Start) {
                    Cancel();
                    return;
                }
            }
            var (delta, centerX, centerY) = ResolveDrag(pointer);
            RestorePreview();
            var canvasSize = _canvas.Bounds.Size;
            foreach (var item in _items) {
                item.Placement.ApplyDelta(delta);
                if (!AutoAdjustAlignmentOnDrag)
                    continue;
                var finalRect = new Rect(item.StartRect.Position + delta, item.StartRect.Size);
                if (delta.X != 0 && canvasSize.Width > 0 && item.Placement.HorizontalPin != HorizontalPin.Stretch) {
                    var nextH = centerX ? HorizontalPin.Center
                        : finalRect.Center.X < canvasSize.Width / 2 ? HorizontalPin.Left : HorizontalPin.Right;
                    item.Placement.ConvertHorizontalPin(nextH, canvasSize.Width, finalRect.X, finalRect.Width);
                }
                if (delta.Y != 0 && canvasSize.Height > 0 && item.Placement.VerticalPin != VerticalPin.Stretch) {
                    var nextV = centerY ? VerticalPin.Center
                        : finalRect.Center.Y < canvasSize.Height / 2 ? VerticalPin.Top : VerticalPin.Bottom;
                    item.Placement.ConvertVerticalPin(nextV, canvasSize.Height, finalRect.Y, finalRect.Height);
                }
            }
        }

        public void Cancel() => RestorePreview();

        void RestorePreview() {
            _feedback?.Clear();
            _handles?.SetMoveDragActive(false);
            foreach (var item in _items)
                _canvas.ClearPreview(item.Host);
        }
    }
}

internal sealed class PlacementReadout : Border {
    const double ScreenMargin = 8;
    const double HandleOutsetBase = 5;
    const double HandleClearance = 18;
    static readonly BoxShadows PillShadow = new(new BoxShadow {
        Blur = 10, OffsetY = 2, Color = Color.FromArgb(48, 0, 0, 0)
    });

    readonly TextBlock _text = new() {
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal PlacementReadout(GizmoContext context, IBrush accent) {
        IsVisible = false;
        IsHitTestVisible = false;
        ZIndex = 100;
        Height = 28;
        MinWidth = 96;
        Padding = new Thickness(10, 0);
        CornerRadius = new CornerRadius(5);
        BorderThickness = new Thickness(1);
        BoxShadow = PillShadow;
        Background = Brush(context, "SolidBackgroundFillColorBaseBrush", Brushes.White);
        BorderBrush = accent;
        _text.Foreground = Brush(context, "TextFillColorPrimaryBrush", Brushes.Black);
        Child = _text;
    }

    static IBrush Brush(GizmoContext context, string key, IBrush fallback) =>
        context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    internal void Show(string text, Rect? avoidOverlayBounds, Point pointer, Size overlaySize, bool preferBelow = false) {
        _text.Text = text;
        Measure(Size.Infinity);
        double pillW = Math.Max(MinWidth, DesiredSize.Width);
        double pillH = Height;
        double maxLeft = Math.Max(ScreenMargin, overlaySize.Width - pillW - ScreenMargin);
        double maxTop = Math.Max(ScreenMargin, overlaySize.Height - pillH - ScreenMargin);

        double left;
        double top;
        if (avoidOverlayBounds is not { } bounds) {
            left = Math.Clamp(pointer.X - pillW / 2, ScreenMargin, maxLeft);
            double preferredTop = pointer.Y > pillH + 20 ? pointer.Y - pillH - 20 : pointer.Y + 20;
            top = Math.Clamp(preferredTop, ScreenMargin, maxTop);
        } else {
            // Leave generous clearance outside both the element edges and any opposing resize pills.
            double outsetX = Math.Max(HandleOutsetBase, ResizeHandles.MinGripSpread + HandleOutsetBase - bounds.Width / 2);
            double outsetY = Math.Max(HandleOutsetBase, ResizeHandles.MinGripSpread + HandleOutsetBase - bounds.Height / 2);
            double clearX = outsetX + HandleClearance;
            double clearY = outsetY + HandleClearance;

            left = Math.Clamp(pointer.X - pillW / 2, ScreenMargin, maxLeft);
            double topAbove = bounds.Top - clearY - pillH;
            double topBelow = bounds.Bottom + clearY;
            bool canAbove = topAbove >= ScreenMargin;
            bool canBelow = topBelow <= maxTop;

            if (preferBelow && canBelow) {
                top = topBelow;
            } else if (canAbove) {
                top = topAbove;
            } else if (canBelow) {
                top = topBelow;
            } else if (bounds.Right + clearX <= maxLeft) {
                left = bounds.Right + clearX;
                top = Math.Clamp(pointer.Y - pillH / 2, ScreenMargin, maxTop);
            } else if (bounds.Left - clearX - pillW >= ScreenMargin) {
                left = bounds.Left - clearX - pillW;
                top = Math.Clamp(pointer.Y - pillH / 2, ScreenMargin, maxTop);
            } else {
                // Element fills the viewport: inset safely inside so edge/corner handles remain clear.
                double innerMinX = Math.Clamp(bounds.Left + clearX, ScreenMargin, maxLeft);
                double innerMaxX = Math.Clamp(bounds.Right - clearX - pillW, innerMinX, maxLeft);
                double innerMinY = Math.Clamp(bounds.Top + clearY, ScreenMargin, maxTop);
                double innerMaxY = Math.Clamp(bounds.Bottom - clearY - pillH, innerMinY, maxTop);
                left = Math.Clamp(pointer.X - pillW / 2, innerMinX, innerMaxX);
                double preferredInnerY = pointer.Y - pillH - 20;
                if (preferredInnerY < innerMinY)
                    preferredInnerY = pointer.Y + 20;
                top = Math.Clamp(preferredInnerY, innerMinY, innerMaxY);
            }
        }

        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
        IsVisible = true;
    }

    internal void Hide() => IsVisible = false;
}

internal sealed class DragFeedbackLayer : Canvas, IDisposable {
    readonly GizmoContext _context;
    readonly FreePlacement _placement;
    readonly FreeCanvas _canvas;
    readonly GuideLinesControl _guides;
    readonly PlacementReadout _readout;

    internal DragFeedbackLayer(GizmoContext context, FreePlacement placement, IBrush accent, PlacementReadout? sharedReadout = null) {
        _context = context;
        _placement = placement;
        _canvas = (FreeCanvas)context.Host.Parent!;
        IsHitTestVisible = false;
        _guides = new GuideLinesControl(this, accent);
        Children.Add(_guides);

        if (sharedReadout != null) {
            _readout = sharedReadout;
        } else {
            _readout = new PlacementReadout(context, accent);
            Children.Add(_readout);
        }

        context.GeometryChanged += UpdateGeometry;
        _canvas.SizeChanged += OnCanvasSizeChanged;
        _placement.PropertyChanged += OnPlacementChanged;
        UpdateGeometry();
    }

    public void Dispose() {
        _context.GeometryChanged -= UpdateGeometry;
        _canvas.SizeChanged -= OnCanvasSizeChanged;
        _placement.PropertyChanged -= OnPlacementChanged;
    }

    void UpdateGeometry() {
        Width = _guides.Width = _context.OverlaySize.Width;
        Height = _guides.Height = _context.OverlaySize.Height;
        _guides.InvalidateVisual();
    }

    // The far edge can move without changing a left/top-pinned child's matrix.
    void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) => _guides.InvalidateVisual();

    void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(FreePlacement.HorizontalPin) or nameof(FreePlacement.VerticalPin))
            _guides.InvalidateVisual();
    }

    internal Rect VisibleArea() {
        var visible = new Rect(_context.OverlaySize);
        var host = _context.Host;
        for (var parent = host.GetVisualParent(); parent != null; parent = parent.GetVisualParent()) {
            if (parent.ClipToBounds && parent.TransformToVisual(host) is { } transform)
                visible = visible.Intersect(new Rect(parent.Bounds.Size).TransformToAABB(transform * _context.LocalToOverlay));
        }
        return visible;
    }

    internal void Show(IReadOnlyList<(Point Start, Point End)> lines, string text, Rect? avoidOverlayBounds, Point pointer, bool preferBelow = false) {
        _guides.SetSnapLines(lines);
        _readout.Show(text, avoidOverlayBounds, pointer, _context.OverlaySize, preferBelow);
    }

    internal void Clear() {
        _guides.SetSnapLines([]);
        _readout.Hide();
    }

    sealed class GuideLinesControl(DragFeedbackLayer layer, IBrush accent) : Control {
        static readonly Pen PinContrast = new(new SolidColorBrush(Colors.White, 0.75), 3, new DashStyle([2, 1.5], 0));
        readonly Pen _pin = new(accent, 1.5, new DashStyle([4, 3], 0));
        readonly Pen _snap = new(accent, 1);
        IReadOnlyList<(Point Start, Point End)> _snapLines = [];

        internal void SetSnapLines(IReadOnlyList<(Point Start, Point End)> lines) {
            if (_snapLines.Count == 0 && lines.Count == 0)
                return;
            _snapLines = lines;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            if (!layer._placement.IsFill && layer._context.Host.IsEffectivelyVisible)
                DrawPins(context);
            for (int i = 0; i < _snapLines.Count; i++)
                context.DrawLine(_snap, _snapLines[i].Start, _snapLines[i].End);
        }

        void DrawPins(DrawingContext context) {
            var placement = layer._placement;
            var child = layer._context.Host.Bounds;
            var parent = layer._canvas.Bounds.Size;
            var matrix = layer._context.ParentToOverlay;
            var center = child.Center;
            using var clip = context.PushClip(layer.VisibleArea());
            if (placement.HorizontalPin is HorizontalPin.Left or HorizontalPin.Center)
                Line(new Point(child.Left, center.Y), new Point(0, center.Y));
            if (placement.HorizontalPin is HorizontalPin.Right or HorizontalPin.Center)
                Line(new Point(child.Right, center.Y), new Point(parent.Width, center.Y));
            if (placement.VerticalPin is VerticalPin.Top or VerticalPin.Center)
                Line(new Point(center.X, child.Top), new Point(center.X, 0));
            if (placement.VerticalPin is VerticalPin.Bottom or VerticalPin.Center)
                Line(new Point(center.X, child.Bottom), new Point(center.X, parent.Height));

            void Line(Point from, Point to) {
                if (from == to)
                    return;
                var a = from.Transform(matrix);
                var b = to.Transform(matrix);
                context.DrawLine(PinContrast, a, b);
                context.DrawLine(_pin, a, b);
            }
        }
    }
}
