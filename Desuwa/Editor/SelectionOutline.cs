using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class SelectionOutline : Control {
    readonly EditorLayer _layer;
    Pen _hover = null!;
    readonly Pen _hoverContrast = new(new SolidColorBrush(Colors.White, 0.75), 2);
    Pen _selection = null!;
    readonly Pen _contrast = new(Brushes.White, 3);
    bool _showBoundary;
    internal HashSet<ElementHost> Replaced { get; } = [];

    public SelectionOutline(EditorLayer layer) {
        _layer = layer;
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
    }

    void UpdateAccentPens() {
        var accent = (_layer.Overlay.TryFindResource("AccentFillColorDefaultBrush", ActualThemeVariant, out var resource)
            ? resource as IBrush : null) ?? Brushes.DodgerBlue;
        _hover = new Pen(accent, 1, DashStyle.Dash);
        _selection = new Pen(accent, 2);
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
        if (_layer.HoveredHost is { } hovered && !Contains(selected, hovered))
            Draw(context, hovered, _hoverContrast, _hover);
        for (int i = 0; i < selected.Count; i++) {
            if (!Replaced.Contains(selected[i]))
                Draw(context, selected[i], _contrast, _selection);
        }
    }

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
