using System;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

internal sealed class WorkbenchHandles : IDisposable {
    readonly EditorWorkspace _workspace;
    readonly EditorLayer _layer;
    readonly InspectorSession _inspector;
    IDrivable? _target;
    bool _outline, _interactive, _allowSelection;
    Matrix _surfaceTransform;

    internal WorkbenchHandles(EditorWorkspace workspace, EditorLayer layer, InspectorSession inspector) {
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
        SetOverlay(target != null, interactive);
        _outline = outline;
        _interactive = interactive;
        _allowSelection = allowSelection;
        _layer.FilterGizmos(target, outline, allowSelection);
        if (changed && target != null)
            _inspector.FocusTarget(target);
        _target = target;
    }

    internal void Explore() {
        Cancel();
        _target = null;
        SetOverlay(true, true);
        _layer.ClearGizmoFilter();
    }

    void SetOverlay(bool visible, bool interactive) {
        var overlay = _layer.Overlay;
        if (visible != overlay.IsVisible) {
            if (visible) overlay.LayoutUpdated += OnLayoutUpdated;
            else overlay.LayoutUpdated -= OnLayoutUpdated;
            overlay.IsVisible = visible;
        }
        overlay.IsHitTestVisible = visible && interactive;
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
        Cancel();
        SetOverlay(false, false);
    }
}
