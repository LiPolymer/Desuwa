using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class SelectionOutline : Control {
    readonly EditorLayer _layer;
    readonly Pen _hover;
    readonly Pen _selection;
    readonly Pen _contrast = new(Brushes.White, 3);
    bool _showBoundary;

    public SelectionOutline(EditorLayer layer) {
        _layer = layer;
        IsHitTestVisible = false;
        var accent = layer.Overlay.TryFindResource("AccentFillColorDefaultBrush", out var resource)
            ? resource as IBrush : null;
        _hover = new Pen(accent ?? Brushes.DodgerBlue, 1, DashStyle.Dash);
        _selection = new Pen(accent ?? Brushes.DodgerBlue, 2);
        Resize();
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
        if (_layer.HoveredHost is { } hovered)
            Draw(context, hovered, _hover);
        foreach (var selected in _layer.SelectedHosts) {
            Draw(context, selected, _contrast);
            Draw(context, selected, _selection);
        }
    }

    void Draw(DrawingContext context, ElementHost host, Pen pen) {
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
        context.DrawLine(pen, tl, tr);
        context.DrawLine(pen, tr, br);
        context.DrawLine(pen, br, bl);
        context.DrawLine(pen, bl, tl);
    }
}
