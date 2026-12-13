using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class GizmoSlot(EditorLayer layer, ElementHost host, object target, GizmoRegistration registration) : IDisposable {
    MountedContext? _context;

    internal ElementHost Host => host;
    internal GizmoContext? Context => _context;

    internal bool Matches(InspectorSection section) =>
        registration.Activation == GizmoActivation.Focused && section.MatchesGizmo(target, registration.IsPlacement);

    internal void Refresh(InspectorSection? section, bool selected, bool hovered) {
        bool active = registration.Activation switch {
            GizmoActivation.Always => true,
            GizmoActivation.Hovered => hovered,
            GizmoActivation.Selected => selected && section == null,
            GizmoActivation.Focused => selected && section != null && Matches(section),
            _ => false
        };
        if (active && _context == null)
            _context = new MountedContext(layer, host, registration, target);
        else if (!active)
            Dispose();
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
        Size _size;

        public override ElementHost Host { get; }
        public override IReadOnlyList<ElementHost> Selection => _layer.SelectedHosts;
        public override CancellationToken Lifetime { get; }
        public override Size OverlaySize => _layer.Overlay.Bounds.Size;
        public override Matrix LocalToOverlay => _local;
        public override Matrix ParentToOverlay => _parent;

        public MountedContext(EditorLayer layer, ElementHost host, GizmoRegistration registration, object target) {
            _layer = layer;
            Host = host;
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
            var local = _layer.Transform(Host);
            if (Host.GetVisualParent() is not { } panel)
                return;
            var parent = _layer.Transform(panel);
            if (_local == local && _parent == parent && _size == TargetSize)
                return;
            _local = local;
            _parent = parent;
            _size = TargetSize;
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
