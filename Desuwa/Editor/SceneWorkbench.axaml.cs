using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;

namespace Desuwa.Editor;

internal enum SessionOwnership { Borrowed, Owned }

/// <summary>One view on a document. The owner chooses input policy and supplies optional overlays.</summary>
internal sealed partial class SceneWorkbench : UserControl, IInspectorHost, IDisposable {
    Window? _owner;
    SceneSession? _session;
    SessionOwnership _ownership;
    HierarchyTree? _tree;
    bool _hover, _disposed;
    internal WorkbenchLayout Layout { get; private set; } = null!;
    internal WorkbenchViewport? Viewport { get; private set; }
    internal SceneSurface? Surface => StageSurfaceHost.Child as SceneSurface;
    internal EditorWorkspace? Workspace { get; private set; }
    internal InspectorSession? Inspector { get; private set; }
    internal WorkbenchHandles? Handles { get; private set; }
    internal event Action? ViewChanged;
    internal event Action? Unmounting;
    internal event Action<PonderDefinition>? LessonRequested;
    internal Func<bool>? OverlayBusy { get; set; }
    internal Action? CancelOverlay { get; set; }

    public Control? StageOverlay { get => StageAdorner.Child; set => StageAdorner.Child = value; }
    public Control? FieldOverlay { get => FieldAdorner.Child; set => FieldAdorner.Child = value; }
    public Control? InspectorOverlay { get => InspectorAdorner.Child; set => InspectorAdorner.Child = value; }
    public Control? StageHighlight { get => StageCue.Child; set => StageCue.Child = value; }
    public Control? InspectorHighlight { get => InspectorCue.Child; set => InspectorCue.Child = value; }

    public SceneWorkbench() {
        InitializeComponent();
        RightHost.Child = null;
        StageBorder.PointerMoved += OnPointer;
        StageBorder.PointerExited += (_, _) => { if (_hover) Surface?.PreviewPointer(null); };
        StageBorder.SizeChanged += (_, _) => InvalidateStage();
        DetachedFromVisualTree += (_, _) => Unmount();
    }

    internal void Initialize(Window owner, string kind) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owner != null) throw new InvalidOperationException("Workbench already initialized.");
        _owner = owner;
        Layout = new WorkbenchLayout(WorkspaceGrid, TreeBorder, InspectorBorder, kind, OnLayoutChanged);
        owner.AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        owner.Deactivated += CancelGestures;
        owner.Closed += OnClosed;
    }

    internal void Mount(SceneSession session, SessionOwnership ownership, Size size, IBrush? background = null,
        bool interactive = true) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owner == null) throw new InvalidOperationException("Initialize the host before mounting.");
        if (_session == session) throw new InvalidOperationException("Session already mounted.");
        Unmount();
        Layout.ResetReveal();
        _session = session;
        _ownership = ownership;
        try {
            var surface = session.CreateSurface("Workbench");
            // Even a borrowed editor session previews hover only. The overlay owns gestures.
            surface.IsHitTestVisible = false;
            KeyboardNavigation.SetTabNavigation(surface, KeyboardNavigationMode.None);
            StageSurfaceHost.Background = background ?? Brushes.Transparent;
            StageSurfaceHost.Child = surface;
            Viewport = new WorkbenchViewport(StageBorder, StageViewbox, StageSurfaceHost, surface, size,
                InvalidateStage, () => Handles?.IsDragging == true || OverlayBusy?.Invoke() == true);
            var registry = session.Registry;
            Workspace = new EditorWorkspace(registry, session.Purpose == ScenePurpose.Editor ? session.History : null);
            Workspace.Add(surface, EditorOverlay, EditorOverlay);
            var commands = new HierarchyCommands(session, Workspace, static () => { }, getOwner: () => _owner);
            Present("hierarchy", "场景树", WorkbenchRegion.Left, context => {
                _tree = new HierarchyTree();
                _tree.Initialize(context.Session.Document.Root, registry, commands, () => commands.CanDuplicate, commands.Duplicate);
                context.Workspace.SelectionChanged += SyncTree;
                context.Lifetime.Register(() => {
                    context.Workspace.SelectionChanged -= SyncTree;
                    _tree = null;
                });
                return (_tree, _tree);
            });
            Present("inspector", "属性", WorkbenchRegion.Right, context => {
                Inspector = new InspectorSession(context.Workspace, registry, this);
                Handles = new WorkbenchHandles(context.Workspace, context.Workspace.ActiveLayer, Inspector);
                context.Lifetime.Register(() => {
                    Handles.Dispose();
                    Handles = null;
                    Inspector = null;
                });
                return (InspectorContent, Inspector);
            });
            SetInput(interactive, interactive);
            if (interactive) Explore();
        } catch {
            Unmount();
            throw;
        }
    }

    internal void Explore() {
        Handles!.Explore();
        Viewport!.Enabled = true;
    }

    internal void SetInput(bool hover, bool inspector) {
        if (_hover && !hover) Surface?.PreviewPointer(null);
        _hover = hover;
        if (!inspector && (TreeHost.IsKeyboardFocusWithin || Sections.IsKeyboardFocusWithin || InspectorHeaderHost.IsKeyboardFocusWithin))
            _owner?.FocusManager?.Focus(null);
        var mode = inspector ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None;
        KeyboardNavigation.SetTabNavigation(Sections, mode);
        KeyboardNavigation.SetTabNavigation(InspectorHeaderHost, mode);
        KeyboardNavigation.SetTabNavigation(TreeHost, mode);
        TreeHost.IsHitTestVisible = Sections.IsHitTestVisible = InspectorHeaderHost.IsHitTestVisible = inspector;
    }

    void OnPointer(object? sender, PointerEventArgs e) {
        if (!_hover || Surface is not { } surface) return;
        var point = e.GetPosition(surface);
        surface.PreviewPointer(Handles?.IsDragging == true || Viewport?.IsPanning == true || OverlayBusy?.Invoke() == true ||
            e.Source is Visual v && (FixtureLayer.IsVisualAncestorOf(v) || StageAdorner.IsVisualAncestorOf(v)) ||
            !new Rect(surface.Bounds.Size).Contains(point) ? null : point);
    }

    internal Point? Position(Control? visual, Point normalized) =>
        visual is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }
            ? visual.TranslatePoint(new Point(normalized.X * visual.Bounds.Width, normalized.Y * visual.Bounds.Height), StageGrid)
            : null;

    void SyncTree() => _tree!.SyncSelection(Workspace!.Selection);
    void OnLayoutChanged() {
        if ((!TreeBorder.IsVisible && TreeHost.IsKeyboardFocusWithin) || (!InspectorBorder.IsVisible && InspectorBorder.IsKeyboardFocusWithin))
            ((IInspectorHost)this).EndInput();
        InvalidateStage();
    }
    void InvalidateStage() {
        if (Workspace is { Layers.Count: > 0 } workspace) workspace.ActiveLayer.InvalidateGeometry();
        ViewChanged?.Invoke();
    }

    void OnKey(object? sender, KeyEventArgs e) {
        if (e.Key != Key.Escape || (Viewport?.IsPanning != true && Handles?.IsDragging != true)) return;
        CancelGestures(sender, e);
        e.Handled = true;
    }

    void CancelGestures(object? sender, EventArgs e) {
        Viewport?.Cancel();
        Handles?.Cancel();
        if (_hover) Surface?.PreviewPointer(null);
        CancelOverlay?.Invoke();
    }

    Window IInspectorHost.HostWindow => _owner!;
    FANavigationView IInspectorHost.InspectorNav => InspectorNav;
    FANavigationViewItem IInspectorHost.PlacementTab => PlacementTab;
    FANavigationViewItemSeparator IInspectorHost.PlacementSeparator => PlacementSeparator;
    FANavigationViewItem IInspectorHost.ComponentTab => ComponentTab;
    FANavigationViewItem IInspectorHost.LayoutTab => LayoutTab;
    FANavigationViewItem IInspectorHost.ModifiersTab => ModifiersTab;
    FANavigationViewItem IInspectorHost.DeveloperTab => DeveloperTab;
    Border IInspectorHost.InspectorHeaderHost => InspectorHeaderHost;
    ScrollViewer IInspectorHost.SectionScroll => SectionScroll;
    Grid IInspectorHost.Sections => Sections;
    void IInspectorHost.SetInspectorCount(int count) {
        EmptyHint.IsVisible = count == 0;
        InspectorNav.IsVisible = InspectorHeaderHost.IsVisible = count > 0;
    }
    void IInspectorHost.EndInput() {
        if (IsKeyboardFocusWithin) _owner?.FocusManager?.Focus(null);
        _tree?.EndInput();
    }
    void IInspectorHost.OpenPonder(PonderDefinition definition, PluginRegistry registry, IServiceProvider services) =>
        LessonRequested?.Invoke(definition);

    internal void Unmount() {
        if (_session == null) return;
        CancelGestures(null, EventArgs.Empty);
        Unmounting?.Invoke();
        SetInput(false, false);
        Viewport?.Dispose();
        Viewport = null;
        ClosePanel(WorkbenchRegion.Overlay);
        ClosePanel(WorkbenchRegion.Bottom);
        ClosePanel(WorkbenchRegion.Right);
        ClosePanel(WorkbenchRegion.Left);
        Workspace?.Dispose();
        Workspace = null;
        EditorOverlay.Children.Clear();
        StageViewbox.Margin = FixtureLayer.Margin = default;
        var surface = Surface;
        StageSurfaceHost.Child = null;
        var session = _session;
        _session = null;
        try { surface?.Dispose(); }
        finally { if (_ownership == SessionOwnership.Owned) session.Dispose(); }
    }

    void OnClosed(object? sender, EventArgs e) => Dispose();
    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Unmount();
        if (_owner != null) {
            _owner.RemoveHandler(KeyDownEvent, OnKey);
            _owner.Deactivated -= CancelGestures;
            _owner.Closed -= OnClosed;
            Layout.Dispose();
            _owner = null;
        }
    }
}
