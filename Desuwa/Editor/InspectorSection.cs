using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Editor;

internal sealed class InspectorSection : InspectorContext, IDisposable {
    readonly EditorWorkspace _workspace;
    readonly CancellationTokenSource _lifetime = new();
    readonly InspectorRegistration? _registration;
    readonly IReadOnlyList<object> _targets;
    readonly Arrangement? _parentLayout;
    readonly InspectorMount? _mount;

    internal Control Panel { get; }
    internal Control? View => _mount?.View;
    public override IReadOnlyList<Element> Selection { get; }
    public override IServiceProvider Services { get; }
    public override CancellationToken Lifetime { get; }
    public override bool IsFocused => _workspace.FocusedSection == this;
    public override void Focus() {
        if (!Lifetime.IsCancellationRequested)
            _workspace.Focus(this);
    }

    public override IReadOnlyList<ElementHost> SelectedHosts => _workspace.ActiveLayer.SelectedHosts;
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

    internal InspectorSection(EditorWorkspace workspace, IReadOnlyList<Element> selection,
        InspectorRegistration registration, IReadOnlyList<object> targets, Arrangement? parentLayout, string title)
        : this(workspace, selection, registration, targets, parentLayout, new InspectorSectionView()) {
        ((InspectorSectionView)Panel).SetContent(registration.Title ?? title, View!);
    }

    // A modifier's focus scope includes its header, even if it has no inspector.
    internal InspectorSection(EditorWorkspace workspace, IReadOnlyList<Element> selection,
        InspectorRegistration? registration, IReadOnlyList<object> targets, Arrangement? parentLayout, Control panel) {
        Panel = panel;
        _workspace = workspace;
        Selection = selection;
        Services = SelectedHosts[0].Context.Services;
        Lifetime = _lifetime.Token;
        _registration = registration;
        _targets = targets;
        _parentLayout = parentLayout;
        try {
            _mount = registration?.Mount(targets, this);
        } catch {
            _lifetime.Cancel();
            _lifetime.Dispose();
            throw;
        }
        Panel.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Panel.GotFocus += OnGotFocus;
        workspace.PreviewChanged += OnPreviewChanged;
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

    internal bool MatchesGizmo(object target, bool placement) {
        if (_parentLayout != null)
            return placement && _parentLayout == target;
        if (!placement) {
            for (int i = 0; i < _targets.Count; i++) {
                if (ReferenceEquals(_targets[i], target))
                    return true;
            }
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
        _mount?.Dispose();
        _lifetime.Dispose();
    }
}
