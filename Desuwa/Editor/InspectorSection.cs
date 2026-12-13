using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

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
        : this(workspace, selection, registration, targets, parentLayout, new StackPanel { Spacing = 8 }) {
        var children = ((StackPanel)Panel).Children;
        var caption = registration.Title ?? title;
        if (selection.Count == 1) {
            // Keep the stack within reach without unmounting collapsed plugin controls.
            var body = new Decorator { Child = View, IsVisible = parentLayout != null && selection[0].Modifiers.Count == 0 };
            children.Add(Disclosure(caption, body));
            children.Add(body);
        } else {
            children.Add(new TextBlock { Text = caption, FontWeight = FontWeight.SemiBold });
            children.Add(View!);
        }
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

    internal static Button Disclosure(string title, Control body, Control? icon = null) {
        var chevron = new FASymbolIcon { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var caption = new TextBlock {
            Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        var prefix = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { chevron } };
        if (icon != null)
            prefix.Children.Add(new Decorator { Width = 16, Height = 16, Child = icon, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(caption, 1);
        row.Children.Add(prefix);
        row.Children.Add(caption);
        var button = new Button {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent, BorderThickness = default, Padding = new Thickness(4, 0), Height = 32
        };
        void Refresh() {
            chevron.Symbol = body.IsVisible ? FASymbol.ChevronDown : FASymbol.ChevronRight;
            var label = $"{(body.IsVisible ? "折叠" : "展开")}{title}";
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
        }
        button.Click += (_, _) => {
            body.IsVisible = !body.IsVisible;
            Refresh();
        };
        Refresh();
        return button;
    }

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
