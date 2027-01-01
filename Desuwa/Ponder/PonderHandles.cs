using System;
using Avalonia;
using Avalonia.Media;
using Desuwa.Editor;
using Desuwa.Framework.Driving;

namespace Desuwa.Ponder;

internal sealed class PonderHandles : IDisposable {
    readonly EditorWorkspace _workspace;
    readonly EditorLayer _layer;
    readonly InspectorSession _inspector;
    IDrivable? _target;
    bool _outline, _interactive, _allowSelection;
    Matrix _surfaceTransform;

    internal PonderHandles(EditorWorkspace workspace, EditorLayer layer, InspectorSession inspector) {
        _workspace = workspace;
        _layer = layer;
        _inspector = inspector;
        layer.Overlay.Background = Brushes.Transparent;
        layer.Overlay.IsHitTestVisible = layer.Overlay.IsVisible = false;
        layer.FilterGizmos(null, false, false);
        workspace.SelectionChanged += OnSelectionChanged;
    }

    internal bool IsDragging => _workspace.IsDragging;
    internal void Cancel() => _workspace.CancelGesture();

    internal void Configure(IDrivable? target, bool outline, bool interactive, bool allowSelection) {
        bool changed = !ReferenceEquals(_target, target);
        if (!changed && _outline == outline && _interactive == interactive && _allowSelection == allowSelection)
            return;

        Cancel();
        var overlay = _layer.Overlay;
        if (_target == null && target != null)
            overlay.LayoutUpdated += OnLayoutUpdated;
        else if (_target != null && target == null)
            overlay.LayoutUpdated -= OnLayoutUpdated;
        _outline = outline;
        _interactive = interactive;
        _allowSelection = allowSelection;
        overlay.IsHitTestVisible = interactive && target != null;
        overlay.IsVisible = target != null;
        _layer.FilterGizmos(target, outline, allowSelection);
        if (changed && target != null)
            _inspector.FocusTarget(target);
        _target = target;
    }

    void OnSelectionChanged() {
        if (_target == null || _workspace.SelectionCount != 1) return;
        if (InspectorSession.TargetOwner(_target) == _workspace.Selection[0])
            _inspector.FocusTarget(_target);
    }

    // The Viewbox can change scale or letterboxing without changing a single
    // scene-local bound. The normal editor observes only paths inside the scene.
    void OnLayoutUpdated(object? sender, EventArgs e) {
        var transform = _layer.Transform(_layer.Surface);
        if (_surfaceTransform == transform) return;
        _surfaceTransform = transform;
        _layer.InvalidateGeometry();
    }

    public void Dispose() {
        _workspace.SelectionChanged -= OnSelectionChanged;
        Configure(null, false, false, false);
    }
}
