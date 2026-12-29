using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed class InspectorSection : InspectorContext, IDisposable {
    readonly EditorWorkspace _workspace;
    readonly CancellationTokenSource _lifetime = new();
    readonly InspectorRegistration? _registration;
    readonly IReadOnlyList<object> _targets;
    readonly Arrangement? _parentLayout;
    readonly InspectorMount? _mount;
    readonly List<DriverSlotButton> _driverButtons = [];

    internal Control Panel { get; }
    // A detached owned-value editor writes an instance override, but its drivers
    // execute in the prefab's local scope, not in the parent wallpaper.
    internal IReadOnlyList<SceneVariable>? ParameterVariables { get; init; }
    public override IReadOnlyList<SceneVariable> Variables => ParameterVariables ?? _workspace.ActiveLayer.Surface.Document.Variables;
    internal Control? View => _mount?.View;
    Control? HeaderDriverButton { get; }
    public override IReadOnlyList<Element> Selection { get; }
    public override IServiceProvider Services { get; }
    public override CancellationToken Lifetime { get; }
    public override IPropertyEditSession? EditSession => _workspace;
    public override bool IsFocused => _workspace.FocusedSection == this;
    public override void Focus() {
        if (!Lifetime.IsCancellationRequested)
            _workspace.Focus(this);
    }

    public override IReadOnlyList<ElementHost> SelectedHosts => Selection.Count == 0 ? [] : _workspace.ActiveLayer.SelectedHosts;
    public override Size OverlaySize => _workspace.ActiveLayer.Overlay.Bounds.Size;
    public override Matrix ParentToOverlay =>
        SelectedHosts.Count > 0 && SelectedHosts[0].GetVisualParent() is { } parent
            ? _workspace.ActiveLayer.Transform(parent) : default;
    public override bool IsPreviewing => _workspace.IsDragging;
    public override bool CancelGesture() {
        if (!IsPreviewing || Lifetime.IsCancellationRequested)
            return false;
        _workspace.CancelGesture();
        return true;
    }

    protected override IDisposable ActivateGizmo(object target, GizmoRegistration registration, Func<ElementHost, Control?> resolve) =>
        _workspace.RequestGizmo(this, target, registration, resolve);
    public override event Action? PreviewChanged;

    protected override ModelRegistration ResolveRegistration(IDrivable target) {
        var registry = _workspace.ActiveLayer.Surface.Registry;
        return target is Placement && _parentLayout != null
            ? registry[_parentLayout].Placement!
            : registry[target.GetType()];
    }

    public override IDisposable BindDriver(DriverField field, IDrivable target) {
        Lifetime.ThrowIfCancellationRequested();
        var slot = ResolveRegistration(target).GetDriverSlots().Single(s => s.Id == field.Slot);
        if (field.Children.Count != 1)
            throw new InvalidOperationException("A driver field needs one editor and no existing binding.");
        if (ParameterVariables == null)
            FieldHost.Identify(field, target, slot.Id);
        var button = new DriverSlotButton(target, [slot], _workspace.ActiveLayer.Surface, _workspace, this, isInline: true);
        button.AttachField(field.Editor);
        field.AttachButton(button);
        var readout = button.CreateLiveReadout();
        field.AttachReadout(readout);
        return new FieldBinding(field, button, readout);
    }

    sealed class FieldBinding(DriverField field, DriverSlotButton button, Control readout) : IDisposable {
        public void Dispose() {
            button.Dispose();
            field.Children.Remove(button);
            field.Children.Remove(readout);
            FieldHost.ClearTarget(field);
        }
    }

    Control? MountDrivers(IDrivable target) {
        var surface = _workspace.ActiveLayer.Surface;
        var slots = ResolveRegistration(target).GetDriverSlots();
        if (slots.Count == 0)
            return null;

        var remaining = new List<DriverSlot>(slots);
        if (View != null)
            Visit(View);
        if (remaining.Count == 0)
            return null;
        var header = new DriverSlotButton(target, remaining, surface, _workspace, this, showBadgeCount: true);
        _driverButtons.Add(header);
        return header;

        // Inspect the logical tree before templates exist. Never descend into the button we add.
        void Visit(ILogical node) {
            if (node is DriverField field) {
                if (field.Children.Count != 1) return;
                for (int i = 0; i < remaining.Count; i++) {
                    var slot = remaining[i];
                    if (slot.Id != field.Slot)
                        continue;
                    if (FieldHost.TargetOf(field) == null)
                        FieldHost.Identify(field, target, slot.Id);
                    var button = new DriverSlotButton(target, [slot], surface, _workspace, this, isInline: true);
                    _driverButtons.Add(button);
                    button.AttachField(field.Editor);
                    field.AttachButton(button);
                    field.AttachReadout(button.CreateLiveReadout());
                    remaining.RemoveAt(i);
                    break;
                }
                return;
            }
            foreach (var child in node.LogicalChildren) {
                Visit(child);
                if (remaining.Count == 0)
                    return;
            }
        }
    }

    internal InspectorSection(EditorWorkspace workspace, IReadOnlyList<Element> selection,
        InspectorRegistration registration, IReadOnlyList<object> targets, Arrangement? parentLayout, string title)
        : this(workspace, selection, registration, targets, parentLayout, new InspectorSectionView()) {
        ((InspectorSectionView)Panel).SetContent(registration.Title ?? title, View!, this);
    }

    // A modifier's focus scope includes its header, even if it has no inspector.
    internal InspectorSection(EditorWorkspace workspace, IReadOnlyList<Element> selection,
        InspectorRegistration? registration, IReadOnlyList<object> targets, Arrangement? parentLayout, Control panel) {
        Panel = panel;
        _workspace = workspace;
        Selection = selection;
        Services = Selection.Count == 0 ? workspace.ActiveLayer.Surface.Root.Services : SelectedHosts[0].Context.Services;
        Lifetime = _lifetime.Token;
        _registration = registration;
        _targets = targets;
        _parentLayout = parentLayout;
        try {
            _mount = registration?.Mount(targets, this);
            if (targets.Count == 1 && targets[0] is IDrivable drivable and not Driver)
                HeaderDriverButton = MountDrivers(drivable);
        } catch {
            foreach (var button in _driverButtons)
                button.Dispose();
            _driverButtons.Clear();
            _lifetime.Cancel();
            _mount?.Dispose();
            _lifetime.Dispose();
            throw;
        }
        Panel.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Panel.GotFocus += OnGotFocus;
        workspace.PreviewChanged += OnPreviewChanged;
    }

    internal void Locate(ParameterSource source) {
        Focus();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (Lifetime.IsCancellationRequested) return;
            if (View?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c =>
                    FieldHost.TargetOf(c) is { } target && target.Model == source.Model &&
                    target.FieldId == source.Field?.Id) is { } control) {
                control.BringIntoView();
                control.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Focusable && c.IsEffectivelyEnabled)?.Focus();
                return;
            }
            foreach (var button in _driverButtons)
                if (button.Locate(source)) return;
            Panel.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal bool CanPublish(IDrivable target, string field) =>
        ParameterVariables == null && target is Element or Desuwa.Framework.Modifiers.Modifier or OwnedModel &&
        ResolveRegistration(target).GetFields().Any(f => f.Id == field);

    internal void AttachHeaderButton(Grid row) {
        if (HeaderDriverButton == null) return;
        row.ColumnSpacing = 4;
        Grid.SetColumn(HeaderDriverButton, 1);
        row.Children.Add(HeaderDriverButton);
    }

    internal static Button Disclosure(string title, Control body, Control? icon = null) =>
        new InspectorDisclosure(title, body, icon);

    internal bool Matches(InspectorRegistration registration, IReadOnlyList<object> targets, Arrangement? parentLayout) {
        if (_registration != registration || _parentLayout != parentLayout || _targets.Count != targets.Count)
            return false;
        for (int i = 0; i < targets.Count; i++) {
            if (!ReferenceEquals(_targets[i], targets[i]))
                return false;
        }
        return true;
    }

    internal bool MatchesGizmo(object target) {
        if (_parentLayout != null)
            return _parentLayout == target;
        for (int i = 0; i < _targets.Count; i++) {
            if (ReferenceEquals(_targets[i], target))
                return true;
        }
        return false;
    }

    void OnPreviewChanged() => PreviewChanged?.Invoke();
    void OnPressed(object? sender, PointerPressedEventArgs e) => Focus();
    void OnGotFocus(object? sender, FocusChangedEventArgs e) => Focus();

    public void Dispose() {
        _workspace.PreviewChanged -= OnPreviewChanged;
        Panel.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
        Panel.GotFocus -= OnGotFocus;
        _workspace.ReleaseGizmo(this);
        if (IsFocused)
            _workspace.Focus(null);
        _lifetime.Cancel();
        foreach (var button in _driverButtons)
            button.Dispose();
        _driverButtons.Clear();
        _mount?.Dispose();
        _lifetime.Dispose();
    }
}
