using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Editor;

internal sealed class EditorLayer : IDisposable {
    readonly EditorWorkspace _workspace;
    readonly PluginRegistry _registry;
    readonly SceneSurface _surface;
    readonly IPrefabResolver? _prefabs;
    readonly IExperienceSettings? _experience;
    readonly Visual _coordinateRoot;
    readonly SelectionOutline _outline;
    readonly OverlayGeometry _geometry;
    readonly List<GizmoSlot> _mounted = [];
    readonly Dictionary<Element, ElementHost> _hosts = [];
    readonly List<Modifier> _modifiers = [];
    readonly List<GizmoSlot> _slots = [];
    int _registeredCount;
    readonly List<ElementHost> _selected = [];
    readonly List<ElementHost> _manipulable = [];
    ElementHost? _hover;
    bool _filtered;
    bool _showOutline;
    IDrivable? _target;
    Element? _owner;
    internal bool AllowSelection { get; private set; } = true;

    internal Canvas Overlay { get; }
    internal SceneSurface Surface => _surface;
    internal Visual CoordinateRoot => _coordinateRoot;
    internal IReadOnlyList<ElementHost> SelectedHosts => _selected;
    // Inspectors may edit locked tree selections; on-canvas gestures may not.
    internal IReadOnlyList<ElementHost> ManipulableHosts => _manipulable;
    internal ElementHost? HoveredHost => _hover;
    internal bool GeometryPending => _geometry.Pending;
    internal void InvalidateGeometry() => _geometry.Invalidate();

    internal EditorLayer(EditorWorkspace workspace, PluginRegistry registry, SceneSurface surface, Canvas overlay,
        Visual? coordinateRoot = null) {
        _workspace = workspace;
        _registry = registry;
        _surface = surface;
        _coordinateRoot = coordinateRoot ?? surface;
        Overlay = overlay;
        _outline = new SelectionOutline(this);
        _geometry = new OverlayGeometry(surface, SyncGeometry);
        if (!workspace.EditingModifierPrefab) Overlay.Children.Add(_outline);
        Overlay.SizeChanged += OnSizeChanged;
        Overlay.PointerPressed += OnPressed;
        Overlay.PointerMoved += OnMoved;
        Overlay.PointerReleased += OnReleased;
        Overlay.PointerCaptureLost += OnCaptureLost;
        Overlay.PointerExited += OnExited;
        Overlay.PointerWheelChanged += OnWheel;
        _surface.ChildrenChanged += OnChildrenChanged;
        _prefabs = surface.Services.Get<IPrefabResolver>();
        if (_prefabs != null)
            _prefabs.PrefabChanged += OnPrefabChanged;
        _experience = surface.Services.Get<IExperienceSettings>();
        if (_experience != null)
            _experience.PropertyChanged += OnExperienceChanged;
    }

    void OnExperienceChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is null or "" or nameof(IExperienceSettings.PowerMode) or nameof(IExperienceSettings.DevMode))
            RefreshGizmos();
    }

    // Both windows cover exactly the same monitor in DIPs. Transform within the scene
    // instead of walking across disconnected Avalonia roots or applying DPI twice.
    internal Matrix Transform(Visual visual) => visual.TransformToVisual(_coordinateRoot) ?? default;
    internal bool Contains(Element element) => _hosts.ContainsKey(element);

    internal Matrix ChildSpace(IContainer parent) {
        _surface.UpdateLayout();
        if (!_hosts.TryGetValue((Element)parent, out var host))
            return default;
        return Transform(FindArrangementHost(host)?.Child ?? host);
    }

    static ArrangementHost? FindArrangementHost(ElementHost host) =>
        host.GetVisualDescendants().OfType<ArrangementHost>()
            .FirstOrDefault(view => ElementHost.GetContext(view) == host.Context);

    internal Point Origin(Element element) =>
        _hosts.TryGetValue(element, out var host) ? default(Point).Transform(Transform(host)) : default;

    internal Size ChildViewportSize(IContainer parent) {
        _surface.UpdateLayout();
        if (!_hosts.TryGetValue((Element)parent, out var host))
            return default;
        return FindArrangementHost(host)?.Viewport?.ViewportSize is { Width: > 0, Height: > 0 } inner
            ? inner : host.Bounds.Size;
    }

    internal Size HostSize(Element element) =>
        _hosts.TryGetValue(element, out var host) ? host.Bounds.Size : default;

    internal void ShowBoundary(bool visible) => _outline.ShowBoundary(visible);

    internal void Rebuild() {
        _workspace.CancelGesture();
        ClearTargets();
        _surface.UpdateLayout();
        foreach (var host in _surface.Hosts) {
            var element = _workspace.ModifierHost is { } draft && _surface.FindHost(draft.Id) == host
                ? draft : host.Context.Element;
            _hosts.Add(element, host);
            element.PropertyChanged += OnModelChanged;
            element.Modifiers.CollectionChanged += OnCollectionChanged;
            if (_workspace.ModifierHost is { } preview) {
                if (element != preview) continue;
            } else {
                if (element.Parent?.Arrangement is { } parent)
                    Register(host, parent, _registry[parent].PlacementGizmos);
                Register(host, element, _registry[element].Gizmos);
                if (element is IContainer container)
                    Register(host, container.Arrangement, _registry[container.Arrangement].Gizmos);
            }
            foreach (var modifier in element.Modifiers) {
                _modifiers.Add(modifier);
                modifier.PropertyChanged += OnModelChanged;
                if (!modifier.IsEnabled) continue;
                var entry = _registry[modifier];
                if (!entry.Gizmos.IsDefaultOrEmpty && ModifierPrefabs.Issue(element, modifier, _registry, _prefabs) == null)
                    Register(host, modifier, entry.Gizmos);
            }
        }
        _registeredCount = _slots.Count;
        _workspace.PruneSelection(this);
        UpdateSelection();
        _workspace.RefreshInspectors(this);
    }

    void Register(ElementHost host, object target, ImmutableArray<GizmoRegistration> registrations) {
        foreach (var registration in registrations)
            _slots.Add(new GizmoSlot(this, host, target, registration));
    }

    void ClearTargets() {
        _geometry.Clear();
        _mounted.Clear();
        _outline.Replaced.Clear();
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
        _manipulable.Clear();
        _hover = null;
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (_workspace.EditingStructure)
            return;
        if (e.PropertyName is nameof(IContainer.Arrangement) or nameof(Element.IsEnabled) ||
            sender is PrefabModifier && e.PropertyName == nameof(PrefabModifier.PrefabId))
            Rebuild();
        else if (e.PropertyName == nameof(Element.IsLocked)) {
            _workspace.CancelGesture();
            // A lock on an ancestor can also change single/group handle mode.
            foreach (var slot in _slots)
                slot.Dispose();
            UpdateSelection();
        }
    }

    void OnPrefabChanged(Guid id) {
        if (_modifiers.Any(m => m is PrefabModifier instance && instance.PrefabId == id))
            OnChildrenChanged();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnChildrenChanged();

    void OnChildrenChanged() {
        if (!_workspace.EditingStructure)
            Rebuild();
    }

    internal void FilterGizmos(IDrivable? target, bool outline, bool allowSelection) {
        _filtered = true;
        _target = target;
        _owner = InspectorSession.TargetOwner(target);
        _showOutline = outline;
        AllowSelection = allowSelection;
        _hover = null;
        UpdateSelection();
    }

    internal void ClearGizmoFilter() {
        _filtered = false;
        _target = null;
        _owner = null;
        AllowSelection = true;
        _outline.IsVisible = true;
        _hover = null;
        UpdateSelection();
    }

    bool InScope(ElementHost host) => !_filtered ||
        _workspace.SelectionCount == 1 && host.Context.Element == _owner && _workspace.Selection[0] == _owner;

    internal void UpdateSelection() {
        // Property slots form a short-lived suffix and share normal routing and disposal.
        for (int i = _slots.Count - 1; i >= _registeredCount; i--) {
            _slots[i].Dispose();
            _slots.RemoveAt(i);
        }
        if (!_selected.Select(host => _workspace.ModifierHost ?? host.Context.Element).SequenceEqual(_workspace.Selection)) {
            // Mount-time contributions (e.g. single-selection handles) depend on the whole group.
            foreach (var slot in _slots)
                slot.Dispose();
        }
        _selected.Clear();
        _manipulable.Clear();
        foreach (var element in _workspace.Selection) {
            if (!_hosts.TryGetValue(element, out var host))
                continue;
            _selected.Add(host);
            if (host.IsEffectivelyVisible && !element.IsEffectivelyLocked())
                _manipulable.Add(host);
            if (_workspace.Property is { } property && (!_filtered || InScope(host) && property.Matches(_target)) &&
                property.Create(this, host) is { } slot)
                _slots.Add(slot);
        }
        if (_filtered)
            _outline.IsVisible = _showOutline && _selected.Count == 1 && InScope(_selected[0]);
        RefreshGizmos();
    }

    internal void Hover(Element? element) {
        var host = element == null || _filtered && element != _owner ? null : _hosts[element];
        if (_hover == host)
            return;
        _hover = host;
        RefreshGizmos();
    }

    internal void RefreshGizmos() {
        // A pinned target retains logical focus while a property editor takes
        // and releases keyboard focus. Ordinary workspaces follow the inspector.
        object? focus = _filtered ? _target : _workspace.FocusedSection;
        bool hasFocusedGizmo = false;
        bool propertyActive = _slots.Count > _registeredCount;
        if (!propertyActive && focus != null) {
            foreach (var slot in _slots) {
                if (_selected.Contains(slot.Host) && slot.Matches(focus, _experience)) {
                    hasFocusedGizmo = true;
                    break;
                }
            }
        }
        _mounted.Clear();
        _outline.Replaced.Clear();
        for (int i = 0; i < _slots.Count; i++) {
            var slot = _slots[i];
            if (i < _registeredCount && (propertyActive || _filtered && (!InScope(slot.Host) || !slot.BelongsTo(_target))))
                slot.Dispose();
            else
                slot.Refresh(hasFocusedGizmo ? focus : null, _selected.Contains(slot.Host), _hover == slot.Host, _experience);
            if (slot.Context is { } context) {
                _mounted.Add(slot);
                if (context.ReplacesSelectionOutline && _selected.Contains(slot.Host))
                    _outline.Replaced.Add(slot.Host);
            }
        }
        ObserveGeometry();
        _outline.InvalidateVisual();
    }

    internal Element? Hit(Point point) {
        // Hit host bounds, not the glyphs inside a widget. Empty space in an unclipped
        // Canvas may have zero size while its children are still visible.
        if (_coordinateRoot != _surface) {
            if (!Transform(_surface).TryInvert(out var inverse)) return null;
            point = point.Transform(inverse);
        }
        var element = Hit(_surface, null, point)?.Context.Element;
        if (!AllowSelection) {
            while (element != null && element != _owner)
                element = element.Parent as Element;
        }
        return element;
    }

    static ElementHost? Hit(Visual visual, Visual? parent, Point point) {
        var host = visual as ElementHost;
        if (!visual.IsVisible || host?.Context.Element.IsLocked == true)
            return null;
        // Pass the point down in each parent's coordinates. Plain layout offsets
        // don't need a transform back through the entire scene for every host.
        var bounds = visual.Bounds;
        if (parent != null) {
            if (visual.RenderTransform == null && !visual.HasMirrorTransform)
                point = new Point(point.X - bounds.X, point.Y - bounds.Y);
            else {
                if (visual.TransformToVisual(parent) is not { } transform || !transform.TryInvert(out var inverse))
                    return null;
                point = point.Transform(inverse);
            }
        }

        bool inside = false;
        bool clipToBounds = visual.ClipToBounds;
        var clip = visual.Clip;
        if (clipToBounds || clip != null || host != null) {
            inside = new Rect(bounds.Size).Contains(point);
            if ((!inside && clipToBounds) || clip?.FillContains(point) == false)
                return null;
        }
        if (host is { Context.Element: not IContainer })
            return inside && !host.Context.Element.IsEffectivelyLocked() ? host : null;

        // Same-Z siblings draw in child order. Once one hits, only earlier visuals
        // with strictly higher ZIndex can cover it; don't hit-test those behind it.
        var visuals = visual.GetVisualChildren();
        var children = visuals as IReadOnlyList<Visual> ?? visuals.ToArray();
        ElementHost? hit = null;
        int z = int.MinValue;
        for (int i = children.Count - 1; i >= 0; i--) {
            var child = children[i];
            int childZ = child.ZIndex;
            if ((hit == null || childZ > z) && Hit(child, visual, point) is { } candidate) {
                z = childZ;
                hit = candidate;
                if (z == int.MaxValue)
                    break;
            }
        }
        return hit ?? (inside && host is { Context.Parent: not null } && !host.Context.Element.IsEffectivelyLocked() ? host : null);
    }

    internal GizmoContext? FindHandle(Visual? source) {
        if (source == null || source == Overlay)
            return null;
        foreach (var slot in _slots) {
            if (!slot.Host.Context.Element.IsEffectivelyLocked() &&
                slot.Context is { Visual: { } visual } context &&
                (source == visual || visual.IsVisualAncestorOf(source)))
                return context;
        }
        return null;
    }

    // Try the topmost contribution first. A declined gesture falls through to placement.
    internal IGizmoGesture? BeginGesture(Element target, GizmoPointer pointer) {
        if (target.IsEffectivelyLocked())
            return null;
        for (int i = _slots.Count - 1; i >= 0; i--) {
            var context = _slots[i].Context;
            if (context != null && context.Host == _hosts[target] && context.BeginGesture?.Invoke(pointer) is { } gesture)
                return gesture;
        }
        return null;
    }

    internal bool HandleKey(Key key, KeyModifiers modifiers) {
        if (_manipulable.Count == 0)
            return false;
        var target = _manipulable[^1].Context.Element;
        for (int i = _slots.Count - 1; i >= 0; i--) {
            var context = _slots[i].Context;
            if (context?.Element.Element == target && context.KeyPressed?.Invoke(key, modifiers) == true)
                return true;
        }
        return false;
    }

    // Embedded previews route hover through their host, which knows the Viewbox
    // transform and excludes tool panels and active drags from the preview.
    bool RoutesPreviewInput => _coordinateRoot != Overlay;

    void OnWheel(object? sender, PointerWheelEventArgs e) {
        if (!RoutesPreviewInput || _workspace.IsDragging)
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
        if (RoutesPreviewInput) _surface.PreviewPointer(e.GetPosition(Overlay));
        _workspace.Move(this, e);
    }
    void OnReleased(object? sender, PointerReleasedEventArgs e) => _workspace.Release(this, e);
    void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _workspace.LostCapture(e.Pointer);
    void OnExited(object? sender, PointerEventArgs e) {
        if (RoutesPreviewInput) _surface.PreviewPointer(null);
        if (!_workspace.IsDragging)
            Hover(null);
    }

    void ObserveGeometry() {
        _geometry.Clear();
        foreach (var slot in _mounted)
            _geometry.Watch(slot.Context!.Target);
        if (_outline.IsVisible)
            foreach (var host in _selected)
                _geometry.Watch(host);
        if (_hover != null)
            _geometry.Watch(_hover);
    }

    void SyncGeometry(bool reparented) {
        if (reparented)
            ObserveGeometry();
        foreach (var slot in _mounted)
            slot.UpdateGeometry();
        if (_selected.Count > _outline.Replaced.Count || _hover != null && !_selected.Contains(_hover))
            _outline.InvalidateVisual();
    }

    void OnSizeChanged(object? sender, SizeChangedEventArgs e) {
        _outline.Resize();
        _geometry.Invalidate();
    }

    public void Dispose() {
        _surface.PreviewPointer(null);
        _surface.ChildrenChanged -= OnChildrenChanged;
        if (_prefabs != null)
            _prefabs.PrefabChanged -= OnPrefabChanged;
        if (_experience != null)
            _experience.PropertyChanged -= OnExperienceChanged;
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
