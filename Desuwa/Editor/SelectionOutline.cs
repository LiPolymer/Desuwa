using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class SelectionOutline : Control {
    static readonly Typeface MonoTypeface = new(new FontFamily("Cascadia Mono, Consolas, monospace"), FontStyle.Normal, FontWeight.SemiBold);
    static readonly IBrush MeasureAccent = new SolidColorBrush(Color.Parse("#E85D4A"));
    static readonly Pen MeasureLinePen = new(MeasureAccent, 1);
    static readonly Pen ParentGuidePen = new(new SolidColorBrush(Color.Parse("#E85D4A"), 0.55), 1, new DashStyle([3, 3], 0));
    static readonly Pen CrosshairPen = new(new SolidColorBrush(Colors.White, 0.75), 1);
    static readonly IBrush HoverBadgeBg = new SolidColorBrush(Color.FromArgb(215, 28, 30, 36));

    readonly EditorLayer _layer;
    readonly IExperienceSettings? _experience;
    IBrush _accentBrush = Brushes.DodgerBlue;
    Pen _hover = null!;
    readonly Pen _hoverContrast = new(new SolidColorBrush(Colors.White, 0.75), 2);
    Pen _selection = null!;
    readonly Pen _contrast = new(Brushes.White, 3);
    bool _showBoundary;
    internal HashSet<ElementHost> Replaced { get; } = [];

    public SelectionOutline(EditorLayer layer) {
        _layer = layer;
        _experience = layer.Surface.Services.Get<IExperienceSettings>();
        IsHitTestVisible = false;
        UpdateAccentPens();
        ActualThemeVariantChanged += (_, _) => {
            UpdateAccentPens();
            InvalidateVisual();
        };
        Resize();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateAccentPens();
        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        if (_experience != null)
            _experience.PropertyChanged -= OnExperienceChanged;
        base.OnDetachedFromVisualTree(e);
    }

    void OnExperienceChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is null or "" or nameof(IExperienceSettings.PowerMode))
            InvalidateVisual();
    }

    void UpdateAccentPens() {
        _accentBrush = (_layer.Overlay.TryFindResource("AccentFillColorDefaultBrush", ActualThemeVariant, out var resource)
            ? resource as IBrush : null) ?? Brushes.DodgerBlue;
        _hover = new Pen(_accentBrush, 1, DashStyle.Dash);
        _selection = new Pen(_accentBrush, 2);
    }

    internal void Resize() {
        Width = _layer.Overlay.Bounds.Width;
        Height = _layer.Overlay.Bounds.Height;
    }

    internal void ShowBoundary(bool visible) {
        _showBoundary = visible;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) {
        if (_showBoundary) {
            var edge = new Rect(Bounds.Size).Deflate(2);
            context.DrawRectangle(null, _contrast, edge);
            context.DrawRectangle(null, _selection, edge);
        }
        var selected = _layer.SelectedHosts;
        var hovered = _layer.HoveredHost;
        bool hoverDistinct = hovered != null && !Contains(selected, hovered);
        if (hoverDistinct)
            Draw(context, hovered!, _hoverContrast, _hover);
        for (int i = 0; i < selected.Count; i++) {
            if (!Replaced.Contains(selected[i]))
                Draw(context, selected[i], _contrast, _selection);
        }

        if (_experience?.PowerMode == true)
            RenderPowerHud(context, selected, hoverDistinct ? hovered : null);
    }

    void RenderPowerHud(DrawingContext context, IReadOnlyList<ElementHost> selected, ElementHost? hovered) {
        if (selected.Count == 1 && TryGetOverlayRect(selected[0], out var selRect)) {
            DrawCrosshair(context, selRect.Center);
            DrawSizePill(context, selRect, $"{selected[0].Bounds.Width:0.#} × {selected[0].Bounds.Height:0.#}", _accentBrush);

            if (hovered != null && TryGetOverlayRect(hovered, out var hovRect)) {
                DrawSpacingBetween(context, selRect, hovRect);
            } else if (selected[0].GetVisualParent() is Visual parent && TryGetVisualOverlayRect(parent, out var parentRect)) {
                DrawParentGuides(context, selRect, parentRect);
            }
        }

        if (hovered != null && TryGetOverlayRect(hovered, out var hRect)) {
            var name = hovered.Context.Element.Name;
            var label = string.IsNullOrWhiteSpace(name)
                ? $"{hovered.Bounds.Width:0.#} × {hovered.Bounds.Height:0.#}"
                : $"{name} · {hovered.Bounds.Width:0.#} × {hovered.Bounds.Height:0.#}";
            DrawTopPill(context, hRect, label, HoverBadgeBg);
        }
    }

    bool TryGetOverlayRect(ElementHost host, out Rect rect) {
        if (!host.IsEffectivelyVisible || host.Bounds.Size == default) {
            rect = default;
            return false;
        }
        rect = new Rect(host.Bounds.Size).TransformToAABB(_layer.Transform(host));
        return rect.Width > 0 && rect.Height > 0;
    }

    bool TryGetVisualOverlayRect(Visual visual, out Rect rect) {
        if (!visual.IsEffectivelyVisible || visual.Bounds.Size == default) {
            rect = default;
            return false;
        }
        rect = new Rect(visual.Bounds.Size).TransformToAABB(_layer.Transform(visual));
        return rect.Width > 0 && rect.Height > 0;
    }

    static void DrawCrosshair(DrawingContext context, Point center) {
        const double r = 4.5;
        context.DrawLine(CrosshairPen, new Point(center.X - r, center.Y), new Point(center.X + r, center.Y));
        context.DrawLine(CrosshairPen, new Point(center.X, center.Y - r), new Point(center.X, center.Y + r));
        context.DrawLine(MeasureLinePen, new Point(center.X - r + 1, center.Y), new Point(center.X + r - 1, center.Y));
        context.DrawLine(MeasureLinePen, new Point(center.X, center.Y - r + 1), new Point(center.X, center.Y + r - 1));
    }

    void DrawParentGuides(DrawingContext context, Rect sel, Rect parent) {
        const double minGap = 4;
        double left = sel.Left - parent.Left;
        double right = parent.Right - sel.Right;
        double top = sel.Top - parent.Top;
        double bottom = parent.Bottom - sel.Bottom;

        if (left >= minGap)
            DrawMeasureSegment(context, new Point(parent.Left, sel.Center.Y), new Point(sel.Left, sel.Center.Y), left, ParentGuidePen);
        if (right >= minGap)
            DrawMeasureSegment(context, new Point(sel.Right, sel.Center.Y), new Point(parent.Right, sel.Center.Y), right, ParentGuidePen);
        if (top >= minGap)
            DrawMeasureSegment(context, new Point(sel.Center.X, parent.Top), new Point(sel.Center.X, sel.Top), top, ParentGuidePen);
        if (bottom >= minGap)
            DrawMeasureSegment(context, new Point(sel.Center.X, sel.Bottom), new Point(sel.Center.X, parent.Bottom), bottom, ParentGuidePen);
    }

    void DrawSpacingBetween(DrawingContext context, Rect a, Rect b) {
        const double minGap = 2;
        // Horizontal gap
        if (b.Left >= a.Right + minGap) {
            double y = MidOverlap(a.Top, a.Bottom, b.Top, b.Bottom);
            DrawMeasureSegment(context, new Point(a.Right, y), new Point(b.Left, y), b.Left - a.Right, MeasureLinePen);
        } else if (a.Left >= b.Right + minGap) {
            double y = MidOverlap(a.Top, a.Bottom, b.Top, b.Bottom);
            DrawMeasureSegment(context, new Point(b.Right, y), new Point(a.Left, y), a.Left - b.Right, MeasureLinePen);
        }

        // Vertical gap
        if (b.Top >= a.Bottom + minGap) {
            double x = MidOverlap(a.Left, a.Right, b.Left, b.Right);
            DrawMeasureSegment(context, new Point(x, a.Bottom), new Point(x, b.Top), b.Top - a.Bottom, MeasureLinePen);
        } else if (a.Top >= b.Bottom + minGap) {
            double x = MidOverlap(a.Left, a.Right, b.Left, b.Right);
            DrawMeasureSegment(context, new Point(x, b.Bottom), new Point(x, a.Top), a.Top - b.Bottom, MeasureLinePen);
        }
    }

    static double MidOverlap(double a0, double a1, double b0, double b1) {
        double lo = Math.Max(a0, b0);
        double hi = Math.Min(a1, b1);
        return hi >= lo ? (lo + hi) * 0.5 : (a0 + a1) * 0.5;
    }

    void DrawMeasureSegment(DrawingContext context, Point p0, Point p1, double distance, Pen pen) {
        context.DrawLine(pen, p0, p1);
        bool horizontal = Math.Abs(p1.X - p0.X) >= Math.Abs(p1.Y - p0.Y);
        const double tick = 3;
        if (horizontal) {
            context.DrawLine(MeasureLinePen, new Point(p0.X, p0.Y - tick), new Point(p0.X, p0.Y + tick));
            context.DrawLine(MeasureLinePen, new Point(p1.X, p1.Y - tick), new Point(p1.X, p1.Y + tick));
        } else {
            context.DrawLine(MeasureLinePen, new Point(p0.X - tick, p0.Y), new Point(p0.X + tick, p0.Y));
            context.DrawLine(MeasureLinePen, new Point(p1.X - tick, p1.Y), new Point(p1.X + tick, p1.Y));
        }
        if (distance < 18)
            return;
        var mid = new Point((p0.X + p1.X) * 0.5, (p0.Y + p1.Y) * 0.5);
        DrawMeasurePill(context, mid, horizontal, $"{distance:0.#}", MeasureAccent);
    }

    void DrawSizePill(DrawingContext context, Rect rect, string text, IBrush background) {
        var ft = MakeText(text);
        double w = ft.Width + 10;
        double h = ft.Height + 4;
        double x = Math.Clamp(rect.Center.X - w * 0.5, 4, Math.Max(4, Bounds.Width - w - 4));
        double y = rect.Bottom + 6;
        if (y + h > Bounds.Height - 4)
            y = Math.Max(4, rect.Top - h - 6);
        var pill = new Rect(x, y, w, h);
        context.DrawRectangle(background, null, pill, 3.5, 3.5);
        context.DrawText(ft, new Point(pill.X + 5, pill.Y + 2));
    }

    void DrawTopPill(DrawingContext context, Rect rect, string text, IBrush background) {
        var ft = MakeText(text);
        double w = ft.Width + 10;
        double h = ft.Height + 4;
        double x = Math.Clamp(rect.Left, 4, Math.Max(4, Bounds.Width - w - 4));
        double y = rect.Top - h - 5;
        if (y < 4)
            y = Math.Min(Bounds.Height - h - 4, rect.Bottom + 5);
        var pill = new Rect(x, y, w, h);
        context.DrawRectangle(background, null, pill, 3.5, 3.5);
        context.DrawText(ft, new Point(pill.X + 5, pill.Y + 2));
    }

    void DrawMeasurePill(DrawingContext context, Point mid, bool horizontal, string text, IBrush background) {
        var ft = MakeText(text);
        double w = ft.Width + 10;
        double h = ft.Height + 4;
        double x, y;
        if (horizontal) {
            x = Math.Clamp(mid.X - w * 0.5, 4, Math.Max(4, Bounds.Width - w - 4));
            y = mid.Y - h - 5;
            if (y < 4)
                y = Math.Min(Bounds.Height - h - 4, mid.Y + 5);
        } else {
            x = mid.X + 6;
            if (x + w > Bounds.Width - 4)
                x = Math.Max(4, mid.X - w - 6);
            y = Math.Clamp(mid.Y - h * 0.5, 4, Math.Max(4, Bounds.Height - h - 4));
        }
        var pill = new Rect(x, y, w, h);
        context.DrawRectangle(background, null, pill, 3.5, 3.5);
        context.DrawText(ft, new Point(pill.X + 5, pill.Y + 2));
    }

    static FormattedText MakeText(string text) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        MonoTypeface,
        10.5,
        Brushes.White);

    static bool Contains(IReadOnlyList<ElementHost> hosts, ElementHost target) {
        for (int i = 0; i < hosts.Count; i++) {
            if (hosts[i] == target)
                return true;
        }
        return false;
    }

    void Draw(DrawingContext context, ElementHost host, Pen contrast, Pen stroke) {
        if (!host.IsEffectivelyVisible || host.Bounds.Size == default)
            return;
        var clip = new Rect(Bounds.Size);
        for (var node = host.GetVisualParent(); node != null; node = node.GetVisualParent()) {
            if (node.ClipToBounds)
                clip = clip.Intersect(new Rect(node.Bounds.Size).TransformToAABB(_layer.Transform(node)));
        }
        using var visible = context.PushClip(clip);
        var bounds = new Rect(host.Bounds.Size);
        var matrix = _layer.Transform(host);
        var tl = bounds.TopLeft.Transform(matrix);
        var tr = bounds.TopRight.Transform(matrix);
        var bl = bounds.BottomLeft.Transform(matrix);
        var br = bounds.BottomRight.Transform(matrix);
        DrawRect(context, contrast, tl, tr, br, bl);
        DrawRect(context, stroke, tl, tr, br, bl);
    }

    static void DrawRect(DrawingContext context, Pen pen, Point tl, Point tr, Point br, Point bl) {
        context.DrawLine(pen, tl, tr);
        context.DrawLine(pen, tr, br);
        context.DrawLine(pen, br, bl);
        context.DrawLine(pen, bl, tl);
    }
}
