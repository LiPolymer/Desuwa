using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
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
            context.Visual = new DragFeedbackLayer(context, accent);
        }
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

        readonly record struct Item(ElementHost Host, FreePlacement Placement, FreeSlot Start, Rect StartRect);
        readonly record struct SnapTarget(double Value, Rect ParentRect, bool IsCanvas);

        readonly Item[] _items;
        readonly Point _origin;
        readonly MovementLimits _limits;
        readonly FreeCanvas _canvas;
        readonly GizmoContext _context;
        readonly Matrix _parentToOverlay;
        readonly DragFeedbackLayer? _feedback;
        readonly Rect _selectionStartRect;
        readonly SnapTarget[] _xTargets;
        readonly SnapTarget[] _yTargets;
        readonly bool _isMultiSelect;

        public Drag(FreeArrangement arrangement, GizmoContext context, FreeCanvas canvas, Point point) {
            _canvas = canvas;
            _context = context;
            _parentToOverlay = context.ParentToOverlay;
            _feedback = context.Visual is ResizeHandles handles ? handles.Feedback : context.Visual as DragFeedbackLayer;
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

        Vector ResolveDelta(GizmoPointer pointer, out bool axisLocked, out List<(Point Start, Point End)> guides) {
            Vector rawOffset = pointer.Position - _origin;
            axisLocked = pointer.Modifiers.HasFlag(KeyModifiers.Shift);
            bool lockX = false, lockY = false;
            if (axisLocked) {
                if (Math.Abs(rawOffset.X) >= Math.Abs(rawOffset.Y)) {
                    rawOffset = new Vector(rawOffset.X, 0);
                    lockY = true;
                } else {
                    rawOffset = new Vector(0, rawOffset.Y);
                    lockX = true;
                }
            }

            var delta = _limits.Constrain(rawOffset);
            guides = [];
            bool snapEnabled = !pointer.Modifiers.HasFlag(KeyModifiers.Alt);
            if (!snapEnabled || _items.Length == 0)
                return delta;

            var movedRect = new Rect(_selectionStartRect.Position + delta, _selectionStartRect.Size);
            double scaleX = new Vector(_parentToOverlay.M11, _parentToOverlay.M12).Length;
            double scaleY = new Vector(_parentToOverlay.M21, _parentToOverlay.M22).Length;

            if (!lockX && scaleX > 0 && TryFindSnap([movedRect.Left, movedRect.Center.X, movedRect.Right], _xTargets, scaleX, out double snapDx, out _))
                delta = new Vector(delta.X + snapDx, delta.Y);
            if (!lockY && scaleY > 0 && TryFindSnap([movedRect.Top, movedRect.Center.Y, movedRect.Bottom], _yTargets, scaleY, out double snapDy, out _))
                delta = new Vector(delta.X, delta.Y + snapDy);

            delta = _limits.ConstrainParent(delta);
            var finalRect = new Rect(_selectionStartRect.Position + delta, _selectionStartRect.Size);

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

            return delta;
        }

        static bool TryFindSnap(ReadOnlySpan<double> probes, SnapTarget[] targets, double scale, out double bestDelta, out SnapTarget bestTarget) {
            double bestDist = SnapThreshold;
            bestDelta = 0;
            bestTarget = default;
            bool found = false;
            foreach (var target in targets) {
                for (int i = 0; i < probes.Length; i++) {
                    double diff = target.Value - probes[i];
                    double dist = Math.Abs(diff) * scale;
                    if (dist <= bestDist) {
                        bestDist = dist;
                        bestDelta = diff;
                        bestTarget = target;
                        found = true;
                    }
                }
            }
            return found;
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

        public void Update(GizmoPointer pointer) {
            // Keep the preview local. Other displays and saves see the last committed values.
            var delta = ResolveDelta(pointer, out bool axisLocked, out var guides);
            foreach (var item in _items)
                _canvas.SetPreview(item.Host, new Rect(item.StartRect.Position + delta, item.StartRect.Size));

            string readout = _isMultiSelect
                ? $"ΔX {FormatSigned(delta.X)} · ΔY {FormatSigned(delta.Y)}"
                : $"X {_items[0].StartRect.X + delta.X:0} · Y {_items[0].StartRect.Y + delta.Y:0}";
            if (axisLocked)
                readout += " · 轴锁";
            _feedback?.Show(guides, readout, pointer.Position);
        }

        static string FormatSigned(double value) {
            double rounded = Math.Round(value);
            if (rounded == 0)
                return "0";
            return rounded > 0 ? $"+{rounded:0}" : $"{rounded:0}";
        }

        public void Complete(GizmoPointer pointer) {
            foreach (var item in _items) {
                if (item.Placement.Slot != item.Start) {
                    Cancel();
                    return;
                }
            }
            var delta = ResolveDelta(pointer, out _, out _);
            RestorePreview();
            var canvasSize = _canvas.Bounds.Size;
            foreach (var item in _items) {
                item.Placement.ApplyDelta(delta);
                if (!AutoAdjustAlignmentOnDrag)
                    continue;
                var finalRect = new Rect(item.StartRect.Position + delta, item.StartRect.Size);
                if (canvasSize.Width > 0 && item.Placement.HorizontalPin != HorizontalPin.Stretch) {
                    double cx = (finalRect.Left + finalRect.Width / 2) / canvasSize.Width;
                    var nextH = cx < 0.5 ? HorizontalPin.Left : HorizontalPin.Right;
                    item.Placement.ConvertHorizontalPin(nextH, canvasSize.Width, finalRect.X, finalRect.Width);
                }
                if (canvasSize.Height > 0 && item.Placement.VerticalPin != VerticalPin.Stretch) {
                    double cy = (finalRect.Top + finalRect.Height / 2) / canvasSize.Height;
                    var nextV = cy < 0.5 ? VerticalPin.Top : VerticalPin.Bottom;
                    item.Placement.ConvertVerticalPin(nextV, canvasSize.Height, finalRect.Y, finalRect.Height);
                }
            }
        }

        public void Cancel() => RestorePreview();

        void RestorePreview() {
            _feedback?.Clear();
            foreach (var item in _items)
                _canvas.ClearPreview(item.Host);
        }
    }
}

internal sealed class DragFeedbackLayer : Canvas {
    readonly GizmoContext _context;
    readonly GuideLinesControl _guides;
    readonly TextBlock _readoutText = new() {
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Border _readout = new() {
        IsVisible = false,
        IsHitTestVisible = false,
        Height = 28,
        MinWidth = 96,
        Padding = new Thickness(8, 0),
        CornerRadius = new CornerRadius(5),
        BorderThickness = new Thickness(1)
    };

    internal DragFeedbackLayer(GizmoContext context, IBrush accent) {
        _context = context;
        IsHitTestVisible = false;
        _guides = new GuideLinesControl(accent) {
            IsVisible = false,
            IsHitTestVisible = false
        };
        Children.Add(_guides);

        _readout.Background = Brush("SolidBackgroundFillColorBaseBrush", Brushes.White);
        _readout.BorderBrush = accent;
        _readoutText.Foreground = Brush("TextFillColorPrimaryBrush", Brushes.Black);
        _readout.Child = _readoutText;
        Children.Add(_readout);
    }

    IBrush Brush(string key, IBrush fallback) =>
        _context.Host.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    internal void Show(IReadOnlyList<(Point Start, Point End)> lines, string text, Point pointer) {
        var overlaySize = _context.OverlaySize;
        Width = overlaySize.Width;
        Height = overlaySize.Height;

        _guides.Width = overlaySize.Width;
        _guides.Height = overlaySize.Height;
        _guides.SetLines(lines);
        _guides.IsVisible = lines.Count > 0;

        _readoutText.Text = text;
        _readout.Measure(Size.Infinity);
        var pillSize = _readout.DesiredSize;
        var left = Math.Clamp(pointer.X - pillSize.Width / 2, 4, Math.Max(4, overlaySize.Width - pillSize.Width - 4));
        var preferredTop = pointer.Y > pillSize.Height + 16 ? pointer.Y - pillSize.Height - 16 : pointer.Y + 16;
        var top = Math.Clamp(preferredTop, 4, Math.Max(4, overlaySize.Height - pillSize.Height - 4));
        SetLeft(_readout, left);
        SetTop(_readout, top);
        _readout.IsVisible = true;
    }

    internal void Clear() {
        _guides.Clear();
        _guides.IsVisible = false;
        _readout.IsVisible = false;
    }

    sealed class GuideLinesControl(IBrush accent) : Control {
        readonly Pen _pen = new(accent, 1);
        readonly List<(Point Start, Point End)> _lines = [];

        internal void SetLines(IReadOnlyList<(Point Start, Point End)> lines) {
            _lines.Clear();
            for (int i = 0; i < lines.Count; i++)
                _lines.Add(lines[i]);
            InvalidateVisual();
        }

        internal void Clear() {
            if (_lines.Count == 0)
                return;
            _lines.Clear();
            InvalidateVisual();
        }

        public override void Render(DrawingContext context) {
            for (int i = 0; i < _lines.Count; i++)
                context.DrawLine(_pen, _lines[i].Start, _lines[i].End);
        }
    }
}
