using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Editor;

internal sealed class EditorLayer : IDisposable {
    readonly EditorWorkspace _workspace;
    readonly PluginRegistry _registry;
    readonly SceneSurface _surface;
    readonly SelectionOutline _outline;
    readonly Dictionary<Element, ElementHost> _hosts = [];
    readonly List<Modifier> _modifiers = [];
    readonly List<GizmoSlot> _slots = [];
    int _registeredCount;
    readonly List<ElementHost> _selected = [];
    ElementHost? _hover;

    internal Canvas Overlay { get; }
    internal IReadOnlyList<ElementHost> SelectedHosts => _selected;
    internal ElementHost? HoveredHost => _hover;

    internal EditorLayer(EditorWorkspace workspace, PluginRegistry registry, SceneSurface surface, Canvas overlay) {
        _workspace = workspace;
        _registry = registry;
        _surface = surface;
        Overlay = overlay;
        _outline = new SelectionOutline(this);
        Overlay.Children.Add(_outline);
        Overlay.SizeChanged += OnSizeChanged;
        Overlay.PointerPressed += OnPressed;
        Overlay.PointerMoved += OnMoved;
        Overlay.PointerReleased += OnReleased;
        Overlay.PointerCaptureLost += OnCaptureLost;
        Overlay.PointerExited += OnExited;
        Overlay.PointerWheelChanged += OnWheel;
        _surface.LayoutUpdated += OnLayoutUpdated;
        _surface.ChildrenChanged += OnChildrenChanged;
    }

    // Both windows cover exactly the same monitor in DIPs. Transform within the scene
    // instead of walking across disconnected Avalonia roots or applying DPI twice.
    internal Matrix Transform(Visual visual) => visual.TransformToVisual(_surface) ?? default;
    internal bool Contains(Element element) => _hosts.ContainsKey(element);

    internal static bool IsEffectivelyLocked(Element element) {
        for (Element? current = element; current != null; current = current.Parent as Element) {
            if (current.IsLocked)
                return true;
        }
        return false;
    }

    internal Matrix ChildSpace(IContainer parent) {
        _surface.UpdateLayout();
        if (!_hosts.TryGetValue((Element)parent, out var host))
            return default;
        var panel = host.GetVisualDescendants().OfType<ArrangementHost>()
            .FirstOrDefault(view => ElementHost.GetContext(view) == host.Context)?.Child;
        return Transform(panel ?? host);
    }

    internal Point Origin(Element element) =>
        _hosts.TryGetValue(element, out var host) ? default(Point).Transform(Transform(host)) : default;

    internal Size ChildViewportSize(IContainer parent) {
        _surface.UpdateLayout();
        if (!_hosts.TryGetValue((Element)parent, out var host))
            return default;
        if (host.GetVisualDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(view => ElementHost.GetContext(view) == host.Context) is { } scroll &&
            scroll.Bounds.Width > 0 && scroll.Bounds.Height > 0) {
            var inner = scroll.Bounds.Size.Deflate(scroll.BorderThickness).Deflate(scroll.Padding);
            if (inner.Width > 0 && inner.Height > 0)
                return inner;
        }
        return host.Bounds.Size;
    }

    internal Size HostSize(Element element) =>
        _hosts.TryGetValue(element, out var host) ? host.Bounds.Size : default;

    internal void ShowBoundary(bool visible) => _outline.ShowBoundary(visible);

    internal void Rebuild() {
        _workspace.CancelGesture();
        ClearTargets();
        _surface.UpdateLayout();
        foreach (var host in _surface.Hosts) {
            var element = host.Context.Element;
            _hosts.Add(element, host);
            element.PropertyChanged += OnModelChanged;
            element.Modifiers.CollectionChanged += OnCollectionChanged;
            if (element.Parent != null)
                Register(host, element.Parent.Arrangement, true);
            Register(host, element);
            if (element is IContainer container)
                Register(host, container.Arrangement);
            foreach (var modifier in element.Modifiers) {
                _modifiers.Add(modifier);
                modifier.PropertyChanged += OnModelChanged;
                if (modifier.IsEnabled && _registry.ModifierIssue(element, _registry[modifier.GetType()], modifier) == null)
                    Register(host, modifier);
            }
        }
        _registeredCount = _slots.Count;
        _workspace.PruneSelection(this);
        UpdateSelection();
        _workspace.RefreshInspectors(this);
    }

    void Register(ElementHost host, object target, bool placement = false) {
        var registrations = _registry[target.GetType()].Gizmos;
        for (int i = 0; i < registrations.Count; i++) {
            var registration = registrations[i];
            if (registration.IsPlacement == placement)
                _slots.Add(new GizmoSlot(this, host, target, registration));
        }
    }

    void ClearTargets() {
        foreach (var slot in _slots)
            slot.Dispose();
        _slots.Clear();
        _registeredCount = 0;
        foreach (var modifier in _modifiers)
            modifier.PropertyChanged -= OnModelChanged;
        _modifiers.Clear();
        foreach (var element in _hosts.Keys) {
            element.PropertyChanged -= OnModelChanged;
            element.Modifiers.CollectionChanged -= OnCollectionChanged;
        }
        _hosts.Clear();
        _selected.Clear();
        _hover = null;
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (_workspace.EditingStructure)
            return;
        if (e.PropertyName is nameof(IContainer.Arrangement) or nameof(Element.IsEnabled))
            Rebuild();
        else if (e.PropertyName == nameof(Element.IsLocked)) {
            _workspace.CancelGesture();
            RefreshGizmos();
        }
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged();

    void OnChildrenChanged() {
        if (!_workspace.EditingStructure)
            Rebuild();
    }

    internal void UpdateSelection() {
        // Property slots form a short-lived suffix and share normal routing and disposal.
        for (int i = _slots.Count - 1; i >= _registeredCount; i--) {
            _slots[i].Dispose();
            _slots.RemoveAt(i);
        }
        if (!_selected.Select(host => host.Context.Element).SequenceEqual(_workspace.Selection)) {
            // Mount-time contributions (e.g. single-selection handles) depend on the whole group.
            foreach (var slot in _slots)
                slot.Dispose();
        }
        _selected.Clear();
        foreach (var element in _workspace.Selection) {
            if (!_hosts.TryGetValue(element, out var host))
                continue;
            _selected.Add(host);
            if (_workspace.Property?.Create(this, host) is { } slot)
                _slots.Add(slot);
        }
        RefreshGizmos();
    }

    internal void Hover(Element? element) {
        var host = element == null ? null : _hosts[element];
        if (_hover == host)
            return;
        _hover = host;
        RefreshGizmos();
    }

    internal void RefreshGizmos() {
        var section = _workspace.FocusedSection;
        bool hasFocusedGizmo = false;
        bool propertyActive = _slots.Count > _registeredCount;
        if (!propertyActive && section != null) {
            foreach (var slot in _slots) {
                if (_selected.Contains(slot.Host) && slot.Matches(section)) {
                    hasFocusedGizmo = true;
                    break;
                }
            }
        }
        for (int i = 0; i < _slots.Count; i++) {
            var slot = _slots[i];
            if (propertyActive && i < _registeredCount)
                slot.Dispose();
            else
                slot.Refresh(hasFocusedGizmo ? section : null, _selected.Contains(slot.Host), _hover == slot.Host);
        }
        _outline.InvalidateVisual();
    }

    internal Element? Hit(Point point) {
        // Hit host bounds, not the glyphs inside a widget. Empty space in an unclipped
        // Canvas may have zero size while its children are still visible.
        return Hit(_surface, point)?.Context.Element;
    }

    ElementHost? Hit(Visual visual, Point point) {
        if (!visual.IsVisible)
            return null;
        if (visual is ElementHost lockedHost && lockedHost.Context.Element.IsLocked)
            return null;
        bool inside = false;
        if (visual.ClipToBounds || visual.Clip != null || visual is ElementHost) {
            if (!Transform(visual).TryInvert(out var inverse))
                return null;
            var local = point.Transform(inverse);
            inside = new Rect(visual.Bounds.Size).Contains(local);
            if ((!inside && visual.ClipToBounds) || visual.Clip?.FillContains(local) == false)
                return null;
        }
        if (visual is ElementHost { Context.Element: not IContainer } leaf)
            return inside && !IsEffectivelyLocked(leaf.Context.Element) ? leaf : null;
        ElementHost? hit = null;
        int z = int.MinValue;
        foreach (var child in visual.GetVisualChildren()) {
            if (child.ZIndex >= z && Hit(child, point) is { } candidate) {
                z = child.ZIndex;
                hit = candidate;
            }
        }
        return hit ?? (inside && visual is ElementHost { Context.Parent: not null } host && !IsEffectivelyLocked(host.Context.Element) ? host : null);
    }

    internal GizmoContext? FindHandle(Visual? source) {
        if (source == null || source == Overlay)
            return null;
        foreach (var slot in _slots) {
            if (!IsEffectivelyLocked(slot.Host.Context.Element) &&
                slot.Context is { Visual: { } visual } context &&
                (source == visual || visual.IsVisualAncestorOf(source)))
                return context;
        }
        return null;
    }

    // Try the topmost contribution first. A declined gesture falls through to placement.
    internal IGizmoGesture? BeginGesture(Element target, GizmoPointer pointer) {
        if (IsEffectivelyLocked(target))
            return null;
        for (int i = _slots.Count - 1; i >= 0; i--) {
            var context = _slots[i].Context;
            if (context?.Element.Element == target && context.BeginGesture?.Invoke(pointer) is { } gesture)
                return gesture;
        }
        return null;
    }

    internal bool HandleKey(Element target, Key key, KeyModifiers modifiers) {
        for (int i = _slots.Count - 1; i >= 0; i--) {
            var context = _slots[i].Context;
            if (context?.Element.Element == target && context.KeyPressed?.Invoke(key, modifiers) == true)
                return true;
        }
        return false;
    }

    void OnWheel(object? sender, PointerWheelEventArgs e) {
        if (_workspace.IsDragging)
            return;
        var point = e.GetPosition(Overlay);
        var delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0
            ? new Vector(e.Delta.Y, 0) : e.Delta;
        for (var node = _surface.InputHitTest(point) as Visual; node != null; node = node.GetVisualParent()) {
            if (node is not ScrollViewer viewport)
                continue;
            var previous = viewport.Offset;
            viewport.Offset -= delta * 48;
            if (viewport.Offset == previous)
                continue;
            e.Handled = true;
            _surface.UpdateLayout();
            _surface.PreviewPointer(point);
            Hover(_workspace.Resolve(Hit(point), e.KeyModifiers.HasFlag(KeyModifiers.Control), false));
            return;
        }
    }

    void OnPressed(object? sender, PointerPressedEventArgs e) => _workspace.Press(this, e);
    void OnMoved(object? sender, PointerEventArgs e) {
        _surface.PreviewPointer(e.GetPosition(Overlay));
        _workspace.Move(this, e);
    }
    void OnReleased(object? sender, PointerReleasedEventArgs e) => _workspace.Release(this, e);
    void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _workspace.LostCapture(e.Pointer);
    void OnExited(object? sender, PointerEventArgs e) {
        _surface.PreviewPointer(null);
        if (!_workspace.IsDragging)
            Hover(null);
    }

    void OnLayoutUpdated(object? sender, EventArgs e) {
        foreach (var slot in _slots)
            slot.UpdateGeometry();
        if (_selected.Count != 0 || _hover != null)
            _outline.InvalidateVisual();
    }

    void OnSizeChanged(object? sender, SizeChangedEventArgs e) => _outline.Resize();

    public void Dispose() {
        _surface.PreviewPointer(null);
        _surface.LayoutUpdated -= OnLayoutUpdated;
        _surface.ChildrenChanged -= OnChildrenChanged;
        Overlay.PointerPressed -= OnPressed;
        Overlay.PointerMoved -= OnMoved;
        Overlay.PointerReleased -= OnReleased;
        Overlay.PointerCaptureLost -= OnCaptureLost;
        Overlay.PointerExited -= OnExited;
        Overlay.PointerWheelChanged -= OnWheel;
        Overlay.SizeChanged -= OnSizeChanged;
        ClearTargets();
        Overlay.Children.Remove(_outline);
    }
}
