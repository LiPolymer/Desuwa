using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>Routes gestures across the inspector, its floating editors and the variables window.</summary>
internal sealed class ParameterPicker : IDisposable {
    readonly Window _panel;
    readonly EditorWorkspace _workspace;
    readonly Action<ParameterSource> _picked;
    readonly IDisposable _moves, _presses, _keys;
    readonly Border _outline = new() { IsHitTestVisible = false, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5) };
    Control? _hover;
    FieldTarget? _identity;
    bool _picking;
    internal event Action? PickingChanged;

    internal ParameterPicker(EditorWorkspace workspace, Window panel, Action<ParameterSource> picked) {
        _workspace = workspace;
        _panel = panel;
        _picked = picked;
        _outline.Bind(Border.BorderBrushProperty, _outline.GetResourceObservable("AccentFillColorDefaultBrush"));
        _moves = InputElement.PointerMovedEvent.AddClassHandler<Window>(Move, RoutingStrategies.Tunnel);
        _presses = InputElement.PointerPressedEvent.AddClassHandler<Window>(Press, RoutingStrategies.Tunnel);
        _keys = InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) => {
            if (IsPicking && e.Key == Key.Escape && (window == panel || InScope(window))) {
                e.Handled = true;
                IsPicking = false;
            }
        }, RoutingStrategies.Tunnel);
    }

    internal bool IsPicking {
        get => _picking;
        set {
            if (_picking == value) return;
            _picking = value;
            ClearHover();
            PickingChanged?.Invoke();
        }
    }

    static bool BelongsTo(Window window, Window owner) {
        for (var current = window; current != null; current = current.Owner as Window)
            if (current == owner) return true;
        return false;
    }

    bool InScope(Window window) => _panel.Owner is Window owner && BelongsTo(window, owner) && !BelongsTo(window, _panel);

    static Control? Hit(object? source, out FieldTarget? target) {
        for (var node = source as Visual; node != null; node = node.GetVisualParent()) {
            if (node is Control control && FieldHost.TargetOf(control) is { } found) {
                target = found;
                return control;
            }
        }
        target = null;
        return null;
    }

    static ParameterSource? Resolve(EditorWorkspace workspace, FieldTarget field) {
        var surface = workspace.ActiveLayer.Surface;
        // Reference equality is important: a detached instance editor can have identical persisted ids.
        return ParameterCatalog.Candidates(surface.Document, surface.Registry).FirstOrDefault(s =>
            ReferenceEquals(s.Model, field.Model) && s.Field?.Id == field.FieldId);
    }

    internal static IDisposable ContextActions(EditorWorkspace workspace, Window owner, Action<ParameterSource> publish) =>
        InputElement.ContextRequestedEvent.AddClassHandler<Window>((window, e) => {
            if (e.Handled || !BelongsTo(window, owner) || Hit(e.Source, out var field) is not { } control ||
                field == null || Resolve(workspace, field) is not { } source) return;
            var menu = new FAMenuFlyout();
            var published = source.Model is SceneVariable { IsExposed: true } ||
                workspace.ActiveLayer.Surface.Document.Parameters.Any(p => p.Target == source.Target);
            var item = new FAMenuFlyoutItem { Text = published ? "在公开参数中定位" : $"公开「{source.Label}」" };
            item.Click += (_, _) => {
                menu.Hide();
                publish(source);
            };
            menu.Items.Add(item);
            e.Handled = true;
            menu.ShowAt(control, e.TryGetPosition(control, out _));
        }, RoutingStrategies.Bubble);

    void Press(Window window, PointerPressedEventArgs e) {
        if (!IsPicking || !InScope(window) || !e.GetCurrentPoint(window).Properties.IsLeftButtonPressed ||
            Hit(e.Source, out var field) == null || field == null || Resolve(_workspace, field) is not { } source) return;
        e.Handled = true;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) IsPicking = false;
        _picked(source);
    }

    void Move(Window window, PointerEventArgs e) {
        if (!IsPicking) return;
        if (!InScope(window)) { ClearHover(); return; }
        var control = Hit(e.Source, out var target);
        if (control == _hover && target == _identity) return;
        ClearHover();
        if (control == null || target == null) return;
        _hover = control;
        _identity = target;
        control.PointerExited += Leave;
        control.DetachedFromVisualTree += Detached;
        if (Resolve(_workspace, target) == null || AdornerLayer.GetAdornerLayer(control) is not { } layer) return;
        AdornerLayer.SetAdornedElement(_outline, control);
        layer.Children.Add(_outline);
    }

    void Leave(object? sender, PointerEventArgs e) => ClearHover();
    void Detached(object? sender, VisualTreeAttachmentEventArgs e) => ClearHover();
    void ClearHover() {
        if (_hover == null) return;
        _hover.PointerExited -= Leave;
        _hover.DetachedFromVisualTree -= Detached;
        _hover = null;
        _identity = null;
        if (_outline.GetVisualParent() is AdornerLayer layer) {
            layer.Children.Remove(_outline);
            AdornerLayer.SetAdornedElement(_outline, null);
        }
    }

    public void Dispose() {
        _moves.Dispose();
        _presses.Dispose();
        _keys.Dispose();
        ClearHover();
    }
}
