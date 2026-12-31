using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Editor;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentAvalonia.UI.Controls;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Ponder;

public partial class PonderWindow : FloatingToolWindow, IInspectorHost {
    static readonly double[] SpeedPresets = [1.0, 0.75, 0.5];

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch _clock = new();
    readonly List<(ProgressBar Bar, TextBlock Label)> _segments = [];

    PluginRegistry? _registry;
    IServiceProvider? _sharedServices;
    PonderRunner? _runner;
    SceneSession? _sandboxSession;
    SceneSurface? _sandboxSurface;
    EditorWorkspace? _workspace;
    HierarchyTree? _tree;
    InspectorSession? _inspector;

    Element? _focusedElement;
    PonderFieldFocusState? _focusedField;
    PonderInteractionScope _activeInteractionScope;
    int _speedIndex;
    internal ViewModels.GalleryViewModel? Gallery { get; init; }

    Window IInspectorHost.HostWindow => this;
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
        InspectorNav.IsVisible = count > 0;
        InspectorHeaderHost.IsVisible = count > 0;
    }

    void IInspectorHost.EndInput() {
        FocusManager?.Focus(null);
        _tree?.EndInput();
    }

    void IInspectorHost.OpenPonder(PonderDefinition definition, PluginRegistry registry, IServiceProvider services) =>
        Load(definition, registry, _sharedServices!);

    // Pass only resource lookup contracts across the lesson boundary. In particular,
    // don't expose the editor's workspace, asset management or scene services.
    sealed class LessonResources(IServiceProvider source) : IServiceProvider {
        public object? GetService(Type type) => type == typeof(IFileResolver) || type == typeof(IPrefabResolver)
            ? source.GetService(type) : null;
    }

    public PonderWindow() {
        InitializeComponent();
        TreeToggle.IsCheckedChanged += (_, _) => {
            bool show = TreeToggle.IsChecked == true;
            TreeBorder.IsVisible = show;
            WorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(show ? 224 : 0);
            WorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(show ? 12 : 0);
        };
        ShadeAbove.Bind(IsVisibleProperty, FieldFocusBox.GetObservable(IsVisibleProperty));
        ShadeBelow.Bind(IsVisibleProperty, FieldFocusBox.GetObservable(IsVisibleProperty));
        _timer.Tick += OnTick;
        StageBorder.PointerMoved += OnStagePointerMoved;
        StageBorder.PointerExited += OnStagePointerExited;
        WorkspaceGrid.AddHandler(PointerPressedEvent, OnWorkspacePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        WorkspaceGrid.AddHandler(PointerReleasedEvent, OnWorkspacePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        WorkspaceGrid.AddHandler(PointerCaptureLostEvent, OnWorkspacePointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        StageBorder.LayoutUpdated += (_, _) => {
            UpdateElementFocusOverlay();
            if (_runner?.Pointer is { } p)
                UpdateVirtualCursorPosition(p);
        };
        SectionsContainer.LayoutUpdated += (_, _) => UpdateFieldFocusOverlay();
        Closed += (_, _) => Cleanup();
    }

    internal void Load(PonderDefinition definition, PluginRegistry registry, IServiceProvider sharedServices) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(sharedServices);

        DetachRunner();
        _registry = registry;
        _sharedServices = sharedServices;
        Heading = $"寻思 · {definition.Title}";

        _runner = new PonderRunner(definition);
        _runner.SceneRebuilt += OnSceneRebuilt;
        _runner.InspectTargetChanged += OnInspectTargetChanged;
        _runner.ElementFocusChanged += OnElementFocusChanged;
        _runner.FieldFocusChanged += OnFieldFocusChanged;
        _runner.TipChanged += OnTipChanged;
        _runner.PointerChanged += OnPointerChanged;
        _runner.InteractionChanged += OnInteractionChanged;
        _runner.ProgressChanged += OnProgressChanged;

        OnSceneRebuilt(_runner.Scene);
        OnInspectTargetChanged(_runner.InspectTarget, _runner.InspectTitle);
        OnElementFocusChanged(_runner.FocusedElement);
        OnFieldFocusChanged(_runner.FocusedField);
        OnTipChanged(_runner.Tip);
        OnPointerChanged(_runner.Pointer);
        OnInteractionChanged(_runner.Interaction);
        OnProgressChanged(_runner.GetProgress());

        _clock.Restart();
        _timer.Start();
    }

    void OnTick(object? sender, EventArgs e) {
        var elapsed = _clock.Elapsed;
        _clock.Restart();
        if (_runner == null)
            return;
        if (elapsed.TotalSeconds > 0.1)
            elapsed = TimeSpan.FromSeconds(0.1);
        double factor = _runner.State == PonderPlaybackState.Playing ? SpeedPresets[_speedIndex] : 1.0;
        _runner.Tick(TimeSpan.FromSeconds(elapsed.TotalSeconds * factor));
    }

    void OnSceneRebuilt(PonderScene scene) {
        DisposeSandbox();
        if (_registry == null || _sharedServices == null)
            return;

        var doc = new SceneDocument(scene.Root);
        _sandboxSession = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Preview, new LessonResources(_sharedServices));
        _sandboxSurface = _sandboxSession.CreateSurface("Ponder");
        _sandboxSurface.Width = scene.StageSize.Width;
        _sandboxSurface.Height = scene.StageSize.Height;

        StageSurfaceHost.Width = scene.StageSize.Width;
        StageSurfaceHost.Height = scene.StageSize.Height;
        StageSurfaceHost.Child = _sandboxSurface;
        StageSurfaceHost.Background = scene.StageBackground is { } bg
            ? new SolidColorBrush(bg)
            : Brushes.Transparent;

        // Mount the exact same EditorWorkspace + HierarchyTree + InspectorSession used by EditorToolWindow.
        _workspace = new EditorWorkspace(_registry, history: null);
        _workspace.Add(_sandboxSurface, EditorOverlay, _sandboxSurface);

        var commands = new HierarchyCommands(_sandboxSession, _workspace, static () => { }, prefabs: null, () => this);
        _tree = new HierarchyTree();
        _tree.Initialize(doc.Root, _registry, commands, static () => false, static () => { });
        TreeHost.Child = _tree;
        _workspace.SelectionChanged += OnWorkspaceSelectionChanged;

        _inspector = new InspectorSession(_workspace, _registry, this);

        BuildSegments(scene.Sections);
        BuildRelatedLinks(scene.RelatedModels);
        ApplyInteractionScope(PonderInteractionScope.None);
    }

    void OnWorkspaceSelectionChanged() {
        if (_workspace != null)
            _tree?.SyncSelection(_workspace.Selection);
    }

    void OnInspectTargetChanged(IDrivable? target, string? title) {
        if (_inspector == null || _sandboxSession == null)
            return;
        if (target != null)
            _inspector.FocusTarget(target);
        else
            _workspace?.Select(_sandboxSession.Document.Root, extend: false);
        Dispatcher.UIThread.Post(UpdateFieldFocusOverlay, DispatcherPriority.Loaded);
    }

    void OnElementFocusChanged(Element? element) {
        _focusedElement = element;
        UpdateElementFocusOverlay();
    }

    void OnFieldFocusChanged(PonderFieldFocusState? focus) {
        _focusedField = focus;
        if (focus != null && _inspector != null) {
            _inspector.FocusTarget(focus.Target);
            Dispatcher.UIThread.Post(() => {
                if (_focusedField != null &&
                    _inspector?.FindFieldHost(_focusedField.Target, _focusedField.FieldId) is { } ctrl) {
                    ctrl.BringIntoView();
                }
                UpdateFieldFocusOverlay();
            }, DispatcherPriority.Loaded);
        } else {
            FieldFocusBox.IsVisible = false;
        }
    }

    void OnTipChanged(PonderTipState? tip) {
        if (tip == null) {
            TipCard.IsVisible = false;
            return;
        }
        TipTitle.Text = tip.Title;
        TipBody.Text = tip.Body;
        TipCard.VerticalAlignment = tip.Placement == PonderTipPlacement.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        TipCard.HorizontalAlignment = tip.Placement switch {
            PonderTipPlacement.Left => HorizontalAlignment.Left,
            PonderTipPlacement.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        TipCard.IsVisible = true;
    }

    void OnPointerChanged(Point? normalized) {
        if (_sandboxSurface == null)
            return;
        if (normalized is not { } norm) {
            VirtualCursor.IsVisible = false;
            if (!_activeInteractionScope.HasFlag(PonderInteractionScope.StageOnly))
                _sandboxSurface.PreviewPointer(null);
            return;
        }

        var surfacePt = new Point(norm.X * _sandboxSurface.Width, norm.Y * _sandboxSurface.Height);
        _sandboxSurface.PreviewPointer(surfacePt);
        UpdateVirtualCursorPosition(norm);
    }

    void UpdateVirtualCursorPosition(Point norm) {
        if (_sandboxSurface == null)
            return;
        var surfacePt = new Point(norm.X * _sandboxSurface.Width, norm.Y * _sandboxSurface.Height);
        var translated = _sandboxSurface.TranslatePoint(surfacePt, StageOverlay);
        if (translated is { } overlayPt) {
            Canvas.SetLeft(VirtualCursor, overlayPt.X - 15);
            Canvas.SetTop(VirtualCursor, overlayPt.Y - 14);
            VirtualCursor.IsVisible = true;
        }
    }

    void OnInteractionChanged(PonderInteractionState? state) {
        if (state == null) {
            InteractionBar.IsVisible = false;
            if (_runner != null)
                _runner.IsUserInteracting = false;
            ApplyInteractionScope(PonderInteractionScope.None);
            return;
        }

        TipCard.IsVisible = false;
        InteractionHint.Text = state.Hint;
        bool goal = state.TotalSeconds == 0;
        InteractionCountdown.Text = goal ? "完成目标后自动继续" : state.IsHeld ? "已暂停倒计时" : $"{state.RemainingSeconds:0.0}s";
        InteractionProgress.IsVisible = !goal;
        ResumeInteractionButton.Content = goal ? "跳过" : "继续";
        InteractionProgress.Value = state.TotalSeconds > 0 ? Math.Clamp(state.RemainingSeconds / state.TotalSeconds, 0, 1) : 0;
        HoldButton.IsVisible = !goal && !state.IsHeld;
        InteractionBar.IsVisible = true;
        if (_activeInteractionScope != state.Scope) ApplyInteractionScope(state.Scope);
    }

    void ApplyInteractionScope(PonderInteractionScope scope) {
        bool stageUnlocked = scope.HasFlag(PonderInteractionScope.StageOnly);
        bool inspectorUnlocked = scope.HasFlag(PonderInteractionScope.InspectorOnly);

        // Forward hover through PreviewPointer only. Raw clicks must never reach
        // shortcut handlers or other interactive wallpaper controls.
        if (!stageUnlocked && _activeInteractionScope.HasFlag(PonderInteractionScope.StageOnly))
            _sandboxSurface?.PreviewPointer(null);
        _activeInteractionScope = scope;
        TreeHost.IsHitTestVisible = inspectorUnlocked;
        Sections.IsHitTestVisible = inspectorUnlocked;
        InspectorHeaderHost.IsHitTestVisible = inspectorUnlocked;

        var accent = this.FindResource("AccentFillColorDefaultBrush") as IBrush;
        var cardStroke = this.FindResource("CardStrokeColorDefaultBrush") as IBrush;

        StageBorder.BorderBrush = stageUnlocked ? accent ?? cardStroke : cardStroke;
        StageBorder.BorderThickness = stageUnlocked ? new Thickness(2) : new Thickness(1);
        InspectorBorder.BorderBrush = inspectorUnlocked ? accent ?? cardStroke : cardStroke;
        InspectorBorder.BorderThickness = inspectorUnlocked ? new Thickness(2) : new Thickness(1);
    }

    void OnProgressChanged(PonderProgressSnapshot progress) {
        CompletionBar.IsVisible = progress.State == PonderPlaybackState.Completed;
        if (CompletionBar.IsVisible) {
            CreateWallpaper.IsVisible = Gallery != null;
            CreateWallpaper.IsEnabled = true;
            CompletionText.Text = "寻思完成。可以重播，或继续探索相关内容。";
        }
        for (int i = 0; i < _segments.Count; i++) {
            var (bar, label) = _segments[i];
            if (i < progress.SectionIndex) {
                bar.Value = 1;
                label.FontWeight = FontWeight.Normal;
                label.Opacity = 0.72;
            } else if (i == progress.SectionIndex) {
                bar.Value = progress.State == PonderPlaybackState.Completed ? 1 : progress.SectionProgress;
                label.FontWeight = FontWeight.SemiBold;
                label.Opacity = 1;
            } else {
                bar.Value = 0;
                label.FontWeight = FontWeight.Normal;
                label.Opacity = 0.55;
            }
        }

        TimecodeText.Text = $"{FormatTime(progress.ElapsedSeconds)} / {FormatTime(progress.TotalSeconds)}";

        bool isPlaying = progress.State == PonderPlaybackState.Playing;
        PlayPauseIcon.Icon = progress.State == PonderPlaybackState.Completed
            ? FluentGlyph.ArrowCounterclockwise
            : isPlaying ? FluentGlyph.Pause : FluentGlyph.Play;
        PlayPauseText.Text = progress.State == PonderPlaybackState.Completed
            ? "重播"
            : isPlaying ? "暂停" : _runner?.Interaction?.TotalSeconds == 0 ? "跳过" : "继续";

        PrevButton.IsEnabled = progress.SectionIndex > 0;
        NextButton.IsEnabled = progress.SectionIndex + 1 < _segments.Count;
        _inspector?.RefreshModifierCards();
    }

    void BuildSegments(IReadOnlyList<PonderSection> sections) {
        SegmentTrack.Children.Clear();
        SegmentTrack.ColumnDefinitions.Clear();
        _segments.Clear();

        for (int i = 0; i < sections.Count; i++) {
            int index = i;
            SegmentTrack.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var bar = new ProgressBar {
                Minimum = 0,
                Maximum = 1,
                Value = 0,
                Height = 3,
                MinHeight = 3
            };
            var label = new TextBlock {
                Text = sections[i].Title,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var button = new Button {
                Padding = new Thickness(0, 2),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = new StackPanel {
                    Spacing = 5,
                    Children = { bar, label }
                }
            };
            button.Click += (_, _) => _runner?.SeekToSection(index);
            Grid.SetColumn(button, i);
            SegmentTrack.Children.Add(button);
            _segments.Add((bar, label));
        }
    }

    void BuildRelatedLinks(IReadOnlyList<Type> relatedTypes) {
        RelatedLinks.Children.Clear();
        if (_registry == null || _sharedServices == null || relatedTypes.Count == 0) {
            RelatedContainer.IsVisible = false;
            return;
        }

        int count = 0;
        foreach (var type in relatedTypes) {
            ModelRegistration? reg = null;
            foreach (var candidate in _registry.Registrations) {
                if (candidate.ModelType == type) {
                    reg = candidate;
                    break;
                }
            }
            if (reg == null || reg.Ponders.Count == 0)
                continue;
            var ponder = reg.Ponders[0];
            var link = new HyperlinkButton {
                Content = ponder.Title,
                Padding = new Thickness(4, 2),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0)
            };
            link.Click += (_, _) => Load(ponder, _registry, _sharedServices);
            RelatedLinks.Children.Add(link);
            count++;
        }
        RelatedContainer.IsVisible = count > 0;
    }

    void UpdateElementFocusOverlay() {
        if (_focusedElement == null || _sandboxSurface == null) {
            ElementFocusBox.IsVisible = false;
            return;
        }
        var host = _sandboxSurface.FindHost(_focusedElement.Id);
        if (host == null || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) {
            ElementFocusBox.IsVisible = false;
            return;
        }
        var topLeft = host.TranslatePoint(new Point(0, 0), StageOverlay);
        var bottomRight = host.TranslatePoint(new Point(host.Bounds.Width, host.Bounds.Height), StageOverlay);
        if (topLeft is not { } tl || bottomRight is not { } br) {
            ElementFocusBox.IsVisible = false;
            return;
        }
        const double pad = 5;
        Canvas.SetLeft(ElementFocusBox, tl.X - pad);
        Canvas.SetTop(ElementFocusBox, tl.Y - pad);
        ElementFocusBox.Width = Math.Max(0, br.X - tl.X + pad * 2);
        ElementFocusBox.Height = Math.Max(0, br.Y - tl.Y + pad * 2);
        ElementFocusBox.IsVisible = true;
    }

    void OnCreateWallpaper(object? sender, RoutedEventArgs e) {
        if (Gallery == null || _sandboxSurface == null || _runner?.State != PonderPlaybackState.Completed) return;
        try {
            var name = Gallery.CreateFromLesson(_runner.Definition.Title, _sandboxSurface);
            CreateWallpaper.IsEnabled = false;
            CompletionText.Text = $"「{name}」已添加到壁纸库，当前桌面保持不变。";
        } catch (Exception ex) {
            CompletionText.Text = $"创建失败：{ex.Message}";
        }
    }

    void UpdateFieldFocusOverlay() {
        if (_focusedField == null || _inspector == null) {
            FieldFocusBox.IsVisible = false;
            return;
        }
        var ctrl = _inspector.FindFieldHost(_focusedField.Target, _focusedField.FieldId);
        if (ctrl == null || !ctrl.IsEffectivelyVisible || ctrl.Bounds.Width <= 0 || ctrl.Bounds.Height <= 0) {
            FieldFocusBox.IsVisible = false;
            return;
        }
        var topLeft = ctrl.TranslatePoint(new Point(0, 0), FieldOverlay);
        var bottomRight = ctrl.TranslatePoint(new Point(ctrl.Bounds.Width, ctrl.Bounds.Height), FieldOverlay);
        if (topLeft is not { } tl || bottomRight is not { } br) {
            FieldFocusBox.IsVisible = false;
            return;
        }
        const double pad = 4;
        Canvas.SetLeft(FieldFocusBox, tl.X - pad);
        Canvas.SetTop(FieldFocusBox, tl.Y - pad);
        FieldFocusBox.Width = Math.Max(0, br.X - tl.X + pad * 2);
        FieldFocusBox.Height = Math.Max(0, br.Y - tl.Y + pad * 2);
        ShadeAbove.Width = ShadeBelow.Width = FieldOverlay.Bounds.Width;
        ShadeAbove.Height = Math.Max(0, tl.Y - pad);
        Canvas.SetTop(ShadeBelow, br.Y + pad);
        ShadeBelow.Height = Math.Max(0, FieldOverlay.Bounds.Height - br.Y - pad);
        FieldFocusBox.IsVisible = true;
    }

    void OnStagePointerMoved(object? sender, PointerEventArgs e) {
        if (!_activeInteractionScope.HasFlag(PonderInteractionScope.StageOnly) || _sandboxSurface == null)
            return;
        var pt = e.GetPosition(_sandboxSurface);
        _sandboxSurface.PreviewPointer(pt);
    }

    void OnStagePointerExited(object? sender, PointerEventArgs e) {
        if (_activeInteractionScope.HasFlag(PonderInteractionScope.StageOnly))
            _sandboxSurface?.PreviewPointer(null);
    }

    void OnWorkspacePointerPressed(object? sender, PointerPressedEventArgs e) {
        if (_runner?.State == PonderPlaybackState.Interacting)
            _runner.IsUserInteracting = true;
    }

    void OnWorkspacePointerReleased(object? sender, PointerReleasedEventArgs e) {
        if (_runner != null)
            _runner.IsUserInteracting = false;
    }

    void OnWorkspacePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) {
        if (_runner != null)
            _runner.IsUserInteracting = false;
    }

    void OnPrevClick(object? sender, RoutedEventArgs e) => _runner?.PreviousSection();
    void OnPlayPauseClick(object? sender, RoutedEventArgs e) => _runner?.TogglePause();
    void OnNextClick(object? sender, RoutedEventArgs e) => _runner?.NextSection();
    void OnReplayClick(object? sender, RoutedEventArgs e) => _runner?.Replay();
    void OnHoldClick(object? sender, RoutedEventArgs e) => _runner?.HoldInteraction();
    void OnResumeInteractionClick(object? sender, RoutedEventArgs e) => _runner?.ResumeInteraction();

    void OnSpeedClick(object? sender, RoutedEventArgs e) {
        _speedIndex = (_speedIndex + 1) % SpeedPresets.Length;
        double speed = SpeedPresets[_speedIndex];
        SpeedButton.Content = speed switch {
            1.0 => "1×",
            0.75 => "0.75×",
            _ => "0.5×"
        };
    }

    static string FormatTime(double seconds) {
        int s = Math.Max(0, (int)Math.Floor(seconds));
        return $"{s / 60:00}:{s % 60:00}";
    }

    void DetachRunner() {
        if (_runner == null) return;
        _runner.SceneRebuilt -= OnSceneRebuilt;
        _runner.InspectTargetChanged -= OnInspectTargetChanged;
        _runner.ElementFocusChanged -= OnElementFocusChanged;
        _runner.FieldFocusChanged -= OnFieldFocusChanged;
        _runner.TipChanged -= OnTipChanged;
        _runner.PointerChanged -= OnPointerChanged;
        _runner.InteractionChanged -= OnInteractionChanged;
        _runner.ProgressChanged -= OnProgressChanged;
        _runner = null;
    }

    void DisposeSandbox() {
        _focusedElement = null;
        _focusedField = null;
        ElementFocusBox.IsVisible = false;
        FieldFocusBox.IsVisible = false;
        VirtualCursor.IsVisible = false;

        _inspector?.Dispose();
        _inspector = null;
        if (_workspace != null)
            _workspace.SelectionChanged -= OnWorkspaceSelectionChanged;
        TreeHost.Child = null;
        _tree?.Dispose();
        _tree = null;
        _workspace?.Dispose();
        _workspace = null;
        EditorOverlay.Children.Clear();

        StageSurfaceHost.Child = null;
        _sandboxSurface?.Dispose();
        _sandboxSurface = null;
        _sandboxSession?.Dispose();
        _sandboxSession = null;
    }

    void Cleanup() {
        _timer.Stop();
        _clock.Stop();
        DetachRunner();
        DisposeSandbox();
    }
}
