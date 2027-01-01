using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

// All displays share document selection, but only one overlay can own a gesture.
internal sealed class EditorWorkspace(PluginRegistry registry, SceneHistory? history = null) : IPropertyEditSession, IDisposable {
    readonly List<EditorLayer> _layers = [];
    readonly List<Element> _selection = [];
    EditorLayer? _active;
    IPointer? _pointer;
    IGizmoGesture? _gesture;
    Point _pressPoint;
    bool _boundaryShown;
    InspectorSection? _focus;
    internal PropertyGizmo? Property { get; private set; }

    internal sealed class PropertyGizmo(EditorWorkspace workspace, InspectorSection owner, object target,
        GizmoRegistration registration, Func<ElementHost, Control?> resolve) : IDisposable {
        internal InspectorSection Owner => owner;
        internal bool Matches(IDrivable? model) {
            if (InspectorSession.SectionTarget(model) is not { } section || !owner.MatchesGizmo(section))
                return false;
            if (model is not OwnedModel)
                return true;
            // A custom property editor can identify the exact owned value (e.g. fill vs stroke).
            var source = target is Control control ? FieldHost.TargetOf(control)?.Model : target as IDrivable;
            return source == null || ReferenceEquals(source, model);
        }
        internal GizmoSlot? Create(EditorLayer layer, ElementHost host) =>
            resolve(host) is { } visual && (visual == host || host.IsVisualAncestorOf(visual))
                ? new GizmoSlot(layer, host, target, registration, visual) : null;

        public void Dispose() {
            if (workspace.Property != this)
                return;
            workspace.CancelGesture();
            workspace.Property = null;
            workspace.Focus(null);
            foreach (var layer in workspace._layers)
                layer.UpdateSelection();
        }
    }

    internal IDisposable RequestGizmo(InspectorSection owner, object target, GizmoRegistration registration,
        Func<ElementHost, Control?> resolve) {
        CancelGesture();
        var request = new PropertyGizmo(this, owner, target, registration, resolve);
        Property = request;
        try {
            foreach (var layer in _layers)
                layer.UpdateSelection();
            return request;
        } catch {
            request.Dispose();
            throw;
        }
    }

    internal void ReleaseGizmo(InspectorSection owner) {
        if (Property?.Owner == owner)
            Property.Dispose();
    }

    internal Element? ModifierHost { get; init; }
    internal EditorToolWindow? ModifierTool { get; set; }
    internal bool EditingPrefab { get; init; }
    internal bool EditingModifierPrefab => ModifierHost != null;
    internal IReadOnlyList<ParameterSource> ParameterCandidates() => ModifierHost is { } host
        ? ModifierPrefabs.Candidates(host.Modifiers, registry, ActiveLayer.Surface.Document.Variables)
        : ParameterCatalog.Candidates(ActiveLayer.Surface.Document, registry);

    public event Action? SelectionChanged;
    internal event Action<IDrivable, string>? BlocksRequested;
    internal bool CanShowBlocks => BlocksRequested != null;
    internal void ShowBlocks(IDrivable model, string field) => BlocksRequested?.Invoke(model, field);

    internal event Action<IDrivable, string?>? ParametersRequested;
    internal void ShowParameters(IDrivable model, string? field = null) => ParametersRequested?.Invoke(model, field);
    public int SelectionCount => _selection.Count;
    internal IReadOnlyList<Element> Selection => _selection;
    internal InspectorSection? FocusedSection => _focus;
    internal EditorLayer ActiveLayer => _active ?? throw new InvalidOperationException("No active display.");
    internal IReadOnlyList<EditorLayer> Layers => _layers;
    internal event Action? PreviewChanged;
    internal event Action? StructureChanged;
    internal bool IsDragging => _gesture != null;
    internal bool EditingStructure { get; private set; }

    internal void Checkpoint() {
        if (!EditingStructure && !IsDragging)
            history?.Checkpoint(_selection);
    }

    public IDisposable BeginEdit(string? description = null) =>
        history != null && !EditingStructure && !IsDragging
            ? history.BeginTransaction(() => _selection)
            : EmptyEdit.Instance;

    sealed class EmptyEdit : IDisposable {
        internal static readonly EmptyEdit Instance = new();
        public void Dispose() { }
    }

    internal void Replay(bool redo) {
        Checkpoint();
        if (history == null || IsDragging || !(redo ? history.CanRedo : history.CanUndo))
            return;
        history.Replay(redo, EditStructure);
    }

    internal void RefreshInspectors(EditorLayer layer) {
        if (!EditingStructure && layer == _active && _selection.Count > 0)
            StructureChanged?.Invoke();
    }

    internal void SetVariableOverrideBypass(Guid id, bool bypass) {
        foreach (var layer in _layers)
            layer.Surface.SetVariableOverrideBypass(id, bypass);
    }

    internal void ClearVariableOverrideBypasses(IEnumerable<Guid> ids) {
        foreach (var id in ids)
            SetVariableOverrideBypass(id, false);
    }

    public void Add(SceneSurface surface, Canvas overlay, Visual? coordinateRoot = null) {
        var layer = new EditorLayer(this, registry, surface, overlay, coordinateRoot);
        _layers.Add(layer);
        _active ??= layer;
        layer.Rebuild();
    }

    // A section stays logically focused while the pointer is operating its overlay handles.
    internal void Focus(InspectorSection? section) {
        if (_focus == section)
            return;
        CancelGesture();
        _focus = section;
        foreach (var layer in _layers)
            layer.RefreshGizmos();
    }

    internal Element? Resolve(Element? leaf, bool deep, bool enter) {
        if (leaf == null || deep)
            return leaf;
        var current = _selection.Count == 0 ? null : _selection[^1];
        var scope = current?.Parent;
        var candidate = leaf;
        while (candidate.Parent is Element parent && parent.Parent != null) {
            if (candidate.Parent == scope || (enter && parent == current))
                break;
            candidate = parent;
        }
        return candidate;
    }

    internal void Select(Element? element, bool extend) {
        CancelGesture();
        if (element == null && _selection.Count == 0)
            return;
        if (!extend && _selection.Count == 1 && _selection[0] == element)
            return;
        Checkpoint();
        // Group edits share a single layout coordinate space.
        if (!extend || element == null || (_selection.Count > 0 && _selection[0].Parent != element.Parent))
            _selection.Clear();
        if (element != null && !_selection.Remove(element))
            _selection.Add(element);
        PublishSelection();
    }

    // Runtime surfaces apply collection changes immediately. Rebuild editing targets
    // only after a group move has completed on every display, never mid-reparent.
    internal void EditStructure(Action edit, IReadOnlyList<Element>? selectAfter = null) {
        CancelGesture();
        Checkpoint();
        bool selectionChanged = false;
        EditingStructure = true;
        try {
            edit();
            if (selectAfter != null) {
                selectionChanged = !_selection.SequenceEqual(selectAfter);
                if (selectionChanged) {
                    Property = null;
                    _focus = null;
                    _selection.Clear();
                    _selection.AddRange(selectAfter);
                }
            }
        } finally {
            foreach (var layer in _layers)
                layer.Rebuild();
            EditingStructure = false;
        }
        Checkpoint();
        if (selectionChanged)
            SelectionChanged?.Invoke();
        else
            StructureChanged?.Invoke();
    }

    internal void PruneSelection(EditorLayer layer) {
        if (_selection.RemoveAll(element => !layer.Contains(element)) != 0)
            PublishSelection();
    }

    void PublishSelection() {
        Checkpoint();
        Property = null;
        _focus = null;
        foreach (var layer in _layers)
            layer.UpdateSelection();
        SelectionChanged?.Invoke();
    }

    internal void Activate(Canvas overlay) => Activate(_layers.Find(layer => layer.Overlay == overlay)!);

    void Activate(EditorLayer layer) {
        if (_active != layer) {
            _active = layer;
            PreviewChanged?.Invoke();
        }
    }

    internal void Press(EditorLayer layer, PointerPressedEventArgs e) {
        if (_gesture != null || !e.GetCurrentPoint(layer.Overlay).Properties.IsLeftButtonPressed)
            return;
        Checkpoint();
        Activate(layer);
        var point = e.GetPosition(layer.Overlay);
        var handle = layer.FindHandle(e.Source as Visual);
        var target = handle?.Host.Context.Element ?? ModifierHost ?? Resolve(layer.Hit(point),
            !layer.AllowSelection || e.KeyModifiers.HasFlag(KeyModifiers.Control), e.ClickCount == 2);
        bool extend = layer.AllowSelection && !EditingModifierPrefab && handle == null && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (handle == null) {
            layer.Hover(target);
            if (layer.AllowSelection && (extend || target == null || !_selection.Contains(target)))
                Select(target, extend);
        }
        e.Handled = true;
        if (target == null || extend || _gesture != null)
            return;
        var pointer = new GizmoPointer(point, e.KeyModifiers);
        var gesture = handle == null ? layer.BeginGesture(target, pointer) : handle.BeginGesture?.Invoke(pointer);
        if (gesture == null)
            return;
        _gesture = gesture;
        _pointer = e.Pointer;
        _pressPoint = point;
        _boundaryShown = false;
        e.Pointer.Capture(layer.Overlay);
        if (e.Pointer.Captured != layer.Overlay)
            CancelGesture();
    }

    internal void Move(EditorLayer layer, PointerEventArgs e) {
        var point = e.GetPosition(layer.Overlay);
        if (_gesture == null)
            layer.Hover(Resolve(layer.Hit(point), !layer.AllowSelection || e.KeyModifiers.HasFlag(KeyModifiers.Control), false));
        else if (_active == layer && e.Pointer == _pointer) {
            if (!_boundaryShown && Point.Distance(point, _pressPoint) >= 3) {
                _boundaryShown = true;
                layer.ShowBoundary(true);
            }
            _gesture.Update(new GizmoPointer(point, e.KeyModifiers));
            PreviewChanged?.Invoke();
        }
    }

    internal void Release(EditorLayer layer, PointerReleasedEventArgs e) {
        if (_gesture == null || _active != layer || _pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        var pointer = new GizmoPointer(e.GetPosition(layer.Overlay), e.KeyModifiers);
        var gesture = _gesture;
        ClearCapture();
        gesture.Complete(pointer);
        Checkpoint();
        PreviewChanged?.Invoke();
        e.Handled = true;
    }

    internal void LostCapture(IPointer pointer) {
        if (_pointer == pointer && pointer.Captured != _active?.Overlay)
            CancelGesture();
    }

    void ClearCapture() {
        var pointer = _pointer;
        _gesture = null;
        _pointer = null;
        if (_boundaryShown) {
            _boundaryShown = false;
            _active?.ShowBoundary(false);
        }
        if (pointer?.Captured == _active?.Overlay)
            pointer?.Capture(null);
    }

    internal void CancelGesture() {
        if (_gesture is not { } gesture)
            return;
        ClearCapture();
        gesture.Cancel();
        PreviewChanged?.Invoke();
    }

    public bool CancelOrDeselect() {
        if (_gesture != null)
            CancelGesture();
        else if (_focus != null)
            Focus(null);
        else if (_selection.Count != 0)
            Select(_selection.Count == 1 && _selection[0].Parent is Element { Parent: not null } parent ? parent : null, false);
        else
            return false;
        return true;
    }

    public bool HandleKey(KeyEventArgs e) {
        if (_gesture != null)
            return true;
        if (_active?.HandleKey(e.Key, e.KeyModifiers) != true)
            return false;
        Checkpoint();
        return true;
    }

    public void Dispose() {
        CancelGesture();
        foreach (var layer in _layers)
            layer.Dispose();
        _layers.Clear();
        _selection.Clear();
        _active = null;
        Property = null;
        _focus = null;
    }
}
