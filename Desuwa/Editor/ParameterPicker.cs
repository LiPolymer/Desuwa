using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

/// <summary>Routes gestures across the inspector, its floating editors and the variables window.</summary>
internal sealed class ParameterPicker : IDisposable {
    static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    readonly Window _panel;
    readonly EditorWorkspace _workspace;
    readonly Action<ParameterSource> _picked;
    readonly IDisposable _moves, _presses, _keys;
    readonly Border _outline = new() { IsHitTestVisible = false, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5) };
    readonly TextBlock _badgeText = new() { FontSize = 11, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Border _badge;
    readonly Panel _adorner;
    readonly Dictionary<Window, Cursor?> _savedCursors = [];
    Control? _hover;
    FieldTarget? _identity;
    bool _picking;
    internal event Action? PickingChanged;

    internal ParameterPicker(EditorWorkspace workspace, Window panel, Action<ParameterSource> picked) {
        _workspace = workspace;
        _panel = panel;
        _picked = picked;
        _badge = new Border {
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = 260,
            Child = _badgeText
        };
        _adorner = new Panel {
            IsHitTestVisible = false,
            ClipToBounds = false,
            Children = { _outline, _badge }
        };
        ApplyBadgeStyle(conflict: false);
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
            if (!value) RestoreCursors();
            PickingChanged?.Invoke();
        }
    }

    void ApplyBadgeStyle(bool conflict) {
        var borderKey = conflict ? "SystemFillColorCautionBrush" : "AccentFillColorDefaultBrush";
        var bgKey = conflict ? "SystemFillColorCautionBackgroundBrush" : "SolidBackgroundFillColorBaseBrush";
        var fgKey = conflict ? "SystemFillColorCautionBrush" : "TextFillColorPrimaryBrush";
        _outline.Bind(Border.BorderBrushProperty, _outline.GetResourceObservable(borderKey));
        _badge.Bind(Border.BorderBrushProperty, _badge.GetResourceObservable(borderKey));
        _badge.Bind(Border.BackgroundProperty, _badge.GetResourceObservable(bgKey));
        _badgeText.Bind(TextBlock.ForegroundProperty, _badgeText.GetResourceObservable(fgKey));
    }

    void EnsureCursor(Window window) {
        if (!_savedCursors.ContainsKey(window)) {
            _savedCursors[window] = window.Cursor;
            window.Cursor = CrossCursor;
            window.Closed += OnWindowClosed;
        }
    }

    void OnWindowClosed(object? sender, EventArgs e) {
        if (sender is not Window window) return;
        window.Closed -= OnWindowClosed;
        _savedCursors.Remove(window);
    }

    void RestoreCursors() {
        foreach (var (window, original) in _savedCursors) {
            window.Closed -= OnWindowClosed;
            window.Cursor = original;
        }
        _savedCursors.Clear();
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

    static (string Text, bool Conflict) Describe(EditorWorkspace workspace, ParameterSource source) {
        var surface = workspace.ActiveLayer.Surface;
        var doc = surface.Document;
        bool existing = doc.Parameters.Any(p => p.Target == source.Target) ||
            source.Model is SceneVariable { IsExposed: true };
        if (existing)
            return ($"已公开 · 点击定位「{source.Label}」", false);
        var overlap = ParameterCatalog.Resolve(doc, surface.Registry)
            .FirstOrDefault(p => p.Source.ConflictsWith(source));
        if (overlap != null)
            return ($"与「{overlap.Name}」重叠", true);
        return ($"公开「{source.Label}」", false);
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
        var (_, conflict) = Describe(_workspace, source);
        if (conflict)
            return;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) IsPicking = false;
        _picked(source);
    }

    void Move(Window window, PointerEventArgs e) {
        if (!IsPicking) return;
        if (!InScope(window)) { ClearHover(); return; }
        EnsureCursor(window);
        var control = Hit(e.Source, out var target);
        if (control == _hover && target == _identity) return;
        ClearHover();
        if (control == null || target == null) return;
        _hover = control;
        _identity = target;
        control.PointerExited += Leave;
        control.DetachedFromVisualTree += Detached;
        if (Resolve(_workspace, target) is not { } source || AdornerLayer.GetAdornerLayer(control) is not { } layer) return;
        var (text, conflict) = Describe(_workspace, source);
        _badgeText.Text = text;
        ApplyBadgeStyle(conflict);
        var topY = control.TranslatePoint(default, layer)?.Y ?? 0;
        _badge.Margin = topY >= 24 ? new Thickness(0, -23, 0, 0) : new Thickness(0, 3, 3, 0);
        AdornerLayer.SetAdornedElement(_adorner, control);
        layer.Children.Add(_adorner);
    }

    void Leave(object? sender, PointerEventArgs e) => ClearHover();
    void Detached(object? sender, VisualTreeAttachmentEventArgs e) => ClearHover();
    void ClearHover() {
        if (_hover == null) return;
        _hover.PointerExited -= Leave;
        _hover.DetachedFromVisualTree -= Detached;
        _hover = null;
        _identity = null;
        if (_adorner.GetVisualParent() is AdornerLayer layer) {
            layer.Children.Remove(_adorner);
            AdornerLayer.SetAdornedElement(_adorner, null);
        }
    }

    public void Dispose() {
        _moves.Dispose();
        _presses.Dispose();
        _keys.Dispose();
        ClearHover();
        RestoreCursors();
    }
}
