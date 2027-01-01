using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class GizmoSlot(EditorLayer layer, ElementHost host, object target, GizmoRegistration registration,
    Control? drawingTarget = null) : IDisposable {
    MountedContext? _context;

    internal ElementHost Host => host;
    internal GizmoContext? Context => _context;

    // A placement registration belongs to the child it manipulates, even though
    // the parent arrangement supplies the implementation.
    internal bool BelongsTo(object? model) => ReferenceEquals(target, model) ||
        ReferenceEquals(model, host.Context.Element) && ReferenceEquals(target, host.Context.Element.Parent?.Arrangement);

    internal bool Matches(object focus, IExperienceSettings? experience = null) =>
        registration.Activation == GizmoActivation.Focused &&
        registration.Requirement.IsSatisfiedBy(experience) &&
        (focus is InspectorSection section ? section.MatchesGizmo(target) : ReferenceEquals(focus, target));

    internal void Refresh(object? focus, bool selected, bool hovered, IExperienceSettings? experience = null) {
        if (!registration.Requirement.IsSatisfiedBy(experience)) {
            Dispose();
            return;
        }
        bool active = registration.Activation switch {
            GizmoActivation.Always => true,
            GizmoActivation.Hovered => hovered,
            GizmoActivation.Selected => selected && focus == null,
            GizmoActivation.Focused => selected && focus != null && Matches(focus, experience),
            _ => false
        };
        if (!active || !host.IsEffectivelyVisible || host.Context.Element.IsEffectivelyLocked()) {
            Dispose();
            return;
        }
        // Element geometry belongs to the view inside padding and transforms.
        // Placement still uses the unmodified host in its parent's coordinates.
        var visual = drawingTarget ?? (target is Modifier modifier ? host.GetLayer(modifier)
            : ReferenceEquals(target, host.Context.Element) ? host.View : null) ?? host;
        if (_context?.Target == visual)
            return;
        Dispose();
        _context = new MountedContext(layer, host, visual, registration, target);
    }

    internal void UpdateGeometry() => _context?.UpdateGeometry();

    public void Dispose() {
        _context?.Dispose();
        _context = null;
    }

    sealed class MountedContext : GizmoContext, IDisposable {
        readonly EditorLayer _layer;
        readonly CancellationTokenSource _lifetime = new();
        readonly IDisposable _mount;
        readonly Control? _visual;
        Matrix _local, _parent;
        Size _size, _overlaySize;
        RelativePoint _origin;

        public override ElementHost Host { get; }
        public override Control Target { get; }
        public override IReadOnlyList<ElementHost> Selection => _layer.ManipulableHosts;
        public override CancellationToken Lifetime { get; }
        public override Size OverlaySize => _layer.Overlay.Bounds.Size;
        // Input can read coordinates before the pending geometry notification is delivered.
        public override Matrix LocalToOverlay => _layer.GeometryPending ? _layer.Transform(Target) : _local;
        public override Matrix ParentToOverlay => _layer.GeometryPending && Host.GetVisualParent() is { } panel
            ? _layer.Transform(panel) : _parent;

        public MountedContext(EditorLayer layer, ElementHost host, Control visual, GizmoRegistration registration, object target) {
            _layer = layer;
            Host = host;
            Target = visual;
            Lifetime = _lifetime.Token;
            UpdateGeometry();
            try {
                _mount = registration.Mount(target, this);
                _visual = Visual;
                if (_visual != null)
                    layer.Overlay.Children.Add(_visual);
            } catch {
                _lifetime.Cancel();
                _mount?.Dispose();
                _lifetime.Dispose();
                throw;
            }
        }

        internal void UpdateGeometry() {
            var local = _layer.Transform(Target);
            if (Host.GetVisualParent() is not { } panel)
                return;
            var parent = _layer.Transform(panel);
            if (_local == local && _parent == parent && _size == TargetSize &&
                _overlaySize == OverlaySize && _origin == Target.RenderTransformOrigin)
                return;
            _local = local;
            _parent = parent;
            _size = TargetSize;
            _overlaySize = OverlaySize;
            _origin = Target.RenderTransformOrigin;
            RaiseGeometryChanged();
        }

        public void Dispose() {
            if (_visual != null)
                _layer.Overlay.Children.Remove(_visual);
            _lifetime.Cancel();
            _mount.Dispose();
            _lifetime.Dispose();
        }
    }
}
