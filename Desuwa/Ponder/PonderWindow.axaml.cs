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
using Avalonia.VisualTree;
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
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Ponder;

public partial class PonderWindow : FloatingToolWindow, IEmbeddedToolHost {
    static readonly double[] SpeedPresets = [1.0, 0.75, 0.5];

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch _clock = new();
    readonly List<(ProgressBar Bar, TextBlock Label)> _segments = [];

    PluginRegistry? _registry;
    IServiceProvider? _sharedServices;
    PonderRunner? _runner;
    SceneSurface? _sandboxSurface => Workbench.Surface;
    EditorWorkspace? _workspace => Workbench.Workspace;
    InspectorSession? _inspector => Workbench.Inspector;
    WorkbenchHandles? _handles => Workbench.Handles;
    PonderFixtures? _fixtures;
    int _stageVersion = -1;
    double _seconds;

    bool IEmbeddedToolHost.TryOpenTool(IEmbeddedToolSource source) => _fixtures?.TryOpen(source) == true;

    protected override void OnEscape() {
        if (Workbench.Viewport?.IsPanning == true) Workbench.Viewport.Cancel();
        else if (_handles?.IsDragging == true) _handles.Cancel();
        else if (GuideLayer.IsDragging) GuideLayer.Cancel();
        else if (_fixtures?.HasManual == true) _fixtures.Pop();
        else base.OnEscape();
    }

    Element? _focusedElement;
    PonderFieldFocusState? _focusedField;
    bool _snapField;
    PonderInteractionScope _activeInteractionScope;
    int _speedIndex;

    // Pass only resource lookup contracts across the lesson boundary. In particular,
    // don't expose the editor's workspace, asset management or scene services.
    sealed class LessonResources(IServiceProvider source) : IServiceProvider {
        public object? GetService(Type type) => type == typeof(IFileResolver) || type == typeof(IPrefabResolver)
            ? source.GetService(type) : null;
    }

    public Control Timeline { get; set; } = null!;

    public PonderWindow() {
        InitializeComponent();
        TipCard.RenderTransform = _tipRise;
        InteractionBar.RenderTransform = _hintRise;
        FinishLabel.RenderTransform = _finishRise;
        SuccessRing.RenderTransform = _ringScale;
        PropertyChanged += (_, e) => {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) RefreshClock();
        };
        Workbench.Unmounting += ReleaseLessonPanels;
        Workbench.Initialize(this, "ponder");
        Workbench.LessonRequested += definition => Load(definition, _registry!, _sharedServices!);
        Workbench.OverlayBusy = () => GuideLayer.IsDragging;
        Workbench.CancelOverlay = GuideLayer.Cancel;
        Workbench.ViewChanged += OnViewChanged;
        TreeToggle.IsChecked = Workbench.Layout.LeftVisible;
        InspectorToggle.IsChecked = Workbench.Layout.RightVisible;
        TreeToggle.IsCheckedChanged += (_, _) => Workbench.Layout.LeftVisible = TreeToggle.IsChecked == true;
        InspectorToggle.IsCheckedChanged += (_, _) => Workbench.Layout.RightVisible = InspectorToggle.IsChecked == true;
        ShadeAbove.Bind(IsVisibleProperty, FieldFocusBox.GetObservable(IsVisibleProperty));
        ShadeBelow.Bind(IsVisibleProperty, FieldFocusBox.GetObservable(IsVisibleProperty));
        _timer.Tick += OnTick;
        Workbench.WorkspaceGrid.AddHandler(PointerPressedEvent, OnWorkspacePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        Workbench.WorkspaceGrid.AddHandler(PointerReleasedEvent, OnWorkspacePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        Workbench.WorkspaceGrid.AddHandler(PointerCaptureLostEvent, OnWorkspacePointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        InteractionBar.SizeChanged += (_, _) => ArrangeTools();
        TipCard.SizeChanged += (_, _) => ArrangeTools();
        Workbench.StageBorder.LayoutUpdated += (_, _) => {
            UpdateElementFocusOverlay();
            UpdateAnchors();
            if (_runner?.Pointer is { } p)
                UpdateVirtualCursorPosition(p);
        };
        Workbench.SectionsContainer.LayoutUpdated += (_, _) => UpdateFieldFocusOverlay();
        Workbench.SectionScroll.ScrollChanged += (_, _) => UpdateFieldFocusOverlay();
        Closed += (_, _) => Cleanup();
    }

    internal void Load(PonderDefinition definition, PluginRegistry registry, IServiceProvider sharedServices) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(sharedServices);

        if (_runner == null) Motion.PreferenceChanged += OnMotionPreferenceChanged;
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
        _runner.GoalReached += OnGoalReached;

        OnSceneRebuilt(_runner.Scene);
        OnInspectTargetChanged(_runner.InspectTarget, _runner.InspectTitle);
        OnElementFocusChanged(_runner.FocusedElement);
        OnFieldFocusChanged(_runner.FocusedField);
        OnTipChanged(_runner.Tip);
        OnPointerChanged(_runner.Pointer);
        OnInteractionChanged(_runner.Interaction);
        OnProgressChanged(_runner.GetProgress());

        RefreshClock();
    }

    void OnTick(object? sender, EventArgs e) {
        var elapsed = _clock.Elapsed;
        _clock.Restart();
        if (_runner == null)
            return;
        if (elapsed.TotalSeconds > 0.1)
            elapsed = TimeSpan.FromSeconds(0.1);
        var runner = _runner;
        var state = runner.State;
        if (state == PonderPlaybackState.Paused) return;
        double scaled = elapsed.TotalSeconds * SpeedPresets[_speedIndex];
        _visualSeconds += scaled;
        // Goals and held exercises can spend an arbitrary time on a single lesson frame.
        bool advancing = state == PonderPlaybackState.Playing ||
            state == PonderPlaybackState.Interacting && !runner.IsUserInteracting && runner.Interaction?.TotalSeconds > 0;
        if (_handles?.IsDragging != true && !GuideLayer.IsDragging) {
            runner.Tick(state == PonderPlaybackState.Playing ? TimeSpan.FromSeconds(scaled) : elapsed);
            if (advancing || state != runner.State) return; // ProgressChanged presented this frame.
        }
        UpdatePresentation();
        RefreshClock();
    }

    void OnSceneRebuilt(PonderScene scene) {
        DisposeSandbox();
        ResetMotion();
        _clock.Reset();
        if (_timer.IsEnabled) _clock.Start();
        if (_registry == null || _sharedServices == null)
            return;

        var doc = new SceneDocument(scene.Root);
        var session = SceneSession.CreateIsolated(doc, _registry, ScenePurpose.Preview, new LessonResources(_sharedServices));
        Workbench.Mount(session, SessionOwnership.Owned, scene.StageSize,
            scene.StageBackground is { } bg ? new SolidColorBrush(bg) : Brushes.Transparent, interactive: false);
        Workbench.Present("lesson.timeline", "时间线", WorkbenchRegion.Bottom, _ => (Timeline, null));
        Workbench.Present("lesson.tools", "教学工具", WorkbenchRegion.Overlay, context => {
            var tools = new Grid();
            _fixtures = new PonderFixtures(tools, Workbench.Sections, context.Session.Services, RefreshClock);
            return (tools, _fixtures);
        });

        BuildSegments(scene.Sections);
        BuildRelatedLinks(scene.RelatedModels);
        ApplyInteractionScope(PonderInteractionScope.None);
    }

    void OnViewChanged() {
        InspectorToggle.IsChecked = Workbench.Layout.RightVisible;
        ArrangeTools();
        UpdateElementFocusOverlay();
        UpdateAnchors();
        if (_runner?.Pointer is { } pointer) UpdateVirtualCursorPosition(pointer);
    }

    void OnInspectTargetChanged(IDrivable? target, string? title) {
        if (_inspector == null || _sandboxSurface == null)
            return;
        if (target != null)
            _inspector.FocusTarget(target);
        else
            _workspace?.Select(_sandboxSurface.Document.Root, extend: false);
        Dispatcher.UIThread.Post(UpdateFieldFocusOverlay, DispatcherPriority.Loaded);
    }

    void OnElementFocusChanged(Element? element) {
        _focusedElement = element;
        UpdateElementFocusOverlay();
    }

    void OnFieldFocusChanged(PonderFieldFocusState? focus) {
        _focusedField = focus;
        if (focus != null) Workbench.Layout.ShowInspector();
        // The inspector may finish layout after the runner has left seek mode.
        _snapField = SnapMotion;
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
            FieldFocusBox.Clear();
            FieldBadge.Clear();
        }
    }

    void OnTipChanged(PonderTipState? tip) {
        if (tip == null) {
            TipCard.IsVisible = false;
            return;
        }
        _tipStart = StartTime;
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
        if (Exploring || _sandboxSurface == null)
            return;
        var translated = Workbench.Position(_sandboxSurface, norm);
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
            if (!Exploring) ApplyInteractionScope(PonderInteractionScope.None);
            return;
        }

        TipCard.IsVisible = false;
        if (!InteractionBar.IsVisible) {
            _interactionStart = StartTime;
            _inviteStart = _visualSeconds;
        }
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

        _activeInteractionScope = scope;
        _stageVersion = -1;
        Workbench.SetInput(stageUnlocked, inspectorUnlocked);
        if (inspectorUnlocked && !Exploring) Workbench.Layout.ShowInspector();
        UpdateScopeIndicators();
    }

    void UpdateScopeIndicators() {
        if (Exploring) return;
        const PonderInteractionScope stage = PonderInteractionScope.StageOnly | PonderInteractionScope.Gizmos |
            PonderInteractionScope.Fixtures | PonderInteractionScope.Guides;
        StageScope.Scope((_activeInteractionScope & stage) != 0, _visualSeconds, SnapMotion);
        InspectorScope.PracticeScope((_activeInteractionScope & PonderInteractionScope.InspectorOnly) != 0, _visualSeconds, SnapMotion);
    }

    void OnProgressChanged(PonderProgressSnapshot progress) {
        _seconds = progress.ElapsedSeconds;
        if (progress.SectionIndex != _activeSection) {
            if (_activeSection >= 0 && _activeSection < _segments.Count)
                _segments[_activeSection].Label.RenderTransform = null;
            _activeSection = progress.SectionIndex;
            _sectionStart = StartTime;
            if (_activeSection < _segments.Count) _segments[_activeSection].Label.RenderTransform = _labelRise;
        }
        if (EnterExploration()) {
            FieldBadge.Clear();
            AnchorBadge.Clear();
            _finishStart = SnapMotion ? null : _visualSeconds;
        }
        if (!Exploring && _runner != null && _stageVersion != _runner.StageVersion) {
            _stageVersion = _runner.StageVersion;
            SyncStage();
        }
        UpdatePresentation();
        RefreshClock();
        TimecodeText.IsVisible = !Exploring;
        ExploreText.IsVisible = Exploring;
        ReplayButton.IsVisible = SpeedButton.IsVisible = !Exploring;
        for (int i = 0; i < _segments.Count; i++) {
            var (bar, label) = _segments[i];
            if (i < progress.SectionIndex) {
                bar.Value = 1;
                label.FontWeight = FontWeight.Normal;
                label.Opacity = 0.72;
            } else if (i == progress.SectionIndex) {
                bar.Value = progress.State == PonderPlaybackState.Completed ? 1 : progress.SectionProgress;
                label.FontWeight = FontWeight.SemiBold;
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

    void SyncStage() {
        if (_runner == null || _inspector == null || _fixtures == null || _handles == null) return;
        var scope = _activeInteractionScope;
        foreach (var fixture in _runner.Fixtures.Keys)
            if (fixture.Target != null) _inspector.FocusTarget(fixture.Target);
        ArrangeTools();
        _fixtures.Sync(_runner.Fixtures, scope.HasFlag(PonderInteractionScope.Fixtures),
            scope.HasFlag(PonderInteractionScope.InspectorOnly) || scope.HasFlag(PonderInteractionScope.Fixtures));
        var handles = _runner.Handles;
        _handles.Configure(handles?.Target, handles?.Outline == true,
            scope.HasFlag(PonderInteractionScope.Gizmos), handles?.AllowSelection == true);
    }

    void ArrangeTools() {
        double left = 0, right = 0;
        if (_runner == null) return;
        foreach (var (fixture, dock) in _explorationFixtures ?? _runner.Fixtures) {
            if (dock is PonderDock.Left or PonderDock.TopLeft or PonderDock.BottomLeft)
                left = Math.Max(left, fixture.Size.Width + 20);
            else if (dock != PonderDock.Center) right = Math.Max(right, fixture.Size.Width + 20);
        }
        double width = Workbench.StageBorder.Bounds.Width;
        double limit = width * (left > 0 && right > 0 ? .33 : .51);
        left = Math.Min(limit, left);
        right = Math.Min(limit, right);
        Workbench.StageViewbox.Margin = new Thickness(left, 0, right, 0);
        double bottom = InteractionBar.IsVisible ? InteractionBar.Bounds.Height + 24 :
            TipCard.IsVisible && TipCard.VerticalAlignment == VerticalAlignment.Bottom ? TipCard.Bounds.Height + 28 : 0;
        Workbench.FixtureLayer.Margin = new Thickness(0, 0, 0, bottom);
        Workbench.FixtureLayer.HorizontalAlignment = left > 0 && right == 0 ? HorizontalAlignment.Left :
            right > 0 && left == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        Workbench.FixtureLayer.Width = left > 0 && right == 0 ? left : right > 0 && left == 0 ? right : double.NaN;
    }

    void UpdateGuides() {
        if (Exploring || _runner == null) return;
        GuideLayer.Update(_runner.Guides, Resolve, _seconds, _activeInteractionScope.HasFlag(PonderInteractionScope.Guides));
    }

    Point? Resolve(PonderAnchor anchor) {
        return anchor switch {
            PonderAnchor.GuidePoint g => GuideLayer.Anchor(g.GuideTarget, g.Key),
            PonderAnchor.StagePoint p => Workbench.Position(_sandboxSurface, p.Position),
            PonderAnchor.ElementPoint p => Workbench.Position(_sandboxSurface?.FindHost(p.Target.Id)?.View, p.Position),
            PonderAnchor.ToolPoint p => Workbench.Position(_fixtures?.Anchor(p.Fixture, p.Key), p.Position),
            _ => null
        };
    }

    void UpdateAnchors() {
        if (Exploring || _runner == null) return;
        if (_runner.FocusAnchor is { } anchor && Resolve(anchor) is { } center) {
            var box = new Rect(center.X - 14, center.Y - 14, 28, 28);
            if (anchor is PonderAnchor.ToolPoint p && _fixtures?.Anchor(p.Fixture, p.Key) is { } control &&
                control.TransformToVisual(StageOverlay) is { } transform)
                box = new Rect(control.Bounds.Size).TransformToAABB(transform).Inflate(3);
            var visible = AnchorFocus.Spotlight(anchor, box, _visualSeconds, SnapMotion);
            if (_runner.AnchorCaption is { Length: > 0 } caption)
                AnchorBadge.Sample(anchor, caption, visible, StageOverlay.Bounds.Size, _visualSeconds,
                    _runner.Interaction == null ? ActionTone.Demonstration : ActionTone.Guidance, snap: SnapMotion);
            else AnchorBadge.Clear();
        } else {
            AnchorFocus.Clear();
            AnchorBadge.Clear();
        }
        if (_runner.PointerAnchor is not { } target) return;
        if (Resolve(target) is not { } point) {
            VirtualCursor.IsVisible = false;
            return;
        }
        if (_runner.PointerFraction < 1 && _runner.PointerFrom is { } from && Resolve(from) is { } origin)
            point = PonderInterpolator.Lerp(origin, point, _runner.PointerFraction);
        Canvas.SetLeft(VirtualCursor, point.X - 15);
        Canvas.SetTop(VirtualCursor, point.Y - 14);
        VirtualCursor.IsVisible = true;
    }

    void UpdateElementFocusOverlay() {
        if (_focusedElement != null && _sandboxSurface?.FindHost(_focusedElement.Id) is { } host &&
            host.Bounds.Width > 0 && host.Bounds.Height > 0) {
            var visual = host.View ?? host;
            if (visual.TransformToVisual(StageOverlay) is { } transform) {
                var box = new Rect(visual.Bounds.Size).TransformToAABB(transform).Inflate(5);
                ElementFocusBox.Spotlight(_focusedElement, box, _visualSeconds, SnapMotion);
                return;
            }
        }
        ElementFocusBox.Clear();
    }

    void UpdateFieldFocusOverlay() {
        if (Exploring) return;
        if (_focusedField == null || _inspector?.FindFieldHost(_focusedField.Target, _focusedField.FieldId) is not { IsEffectivelyVisible: true } ctrl ||
            ctrl.Bounds.Width <= 0 || ctrl.Bounds.Height <= 0 ||
            ctrl.TranslatePoint(default, FieldOverlay) is not { } tl ||
            ctrl.TranslatePoint(new Point(ctrl.Bounds.Width, ctrl.Bounds.Height), FieldOverlay) is not { } br) {
            FieldFocusBox.Clear();
            FieldBadge.Clear();
            return;
        }
        var box = FieldFocusBox.FocusField(_focusedField, new Rect(tl, br).Inflate(4), _visualSeconds, _snapField || SnapMotion);
        ShadeAbove.Width = ShadeBelow.Width = FieldOverlay.Bounds.Width;
        ShadeAbove.Height = Math.Max(0, box.Top);
        Canvas.SetTop(ShadeBelow, box.Bottom);
        ShadeBelow.Height = Math.Max(0, FieldOverlay.Bounds.Height - box.Bottom);
        _fieldBox = box;
        UpdateFieldBadge();
    }

    void OnWorkspacePointerPressed(object? sender, PointerPressedEventArgs e) {
        if (_runner?.State is PonderPlaybackState.Interacting or PonderPlaybackState.InteractionHeld) {
            _runner.IsUserInteracting = true;
            UpdateInvitation();
        }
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
        _runner.GoalReached -= OnGoalReached;
        _runner = null;
    }

    void DisposeSandbox() => Workbench.Unmount();

    void ReleaseLessonPanels() {
        if (_workspace != null) _workspace.SelectionChanged -= OnExplorationSelectionChanged;
        FieldBadge.Clear();
        AnchorBadge.Clear();
        _focusedElement = null;
        _focusedField = null;
        ElementFocusBox.Clear();
        FieldFocusBox.Clear();
        StageScope.Clear();
        InspectorScope.Clear();
        VirtualCursor.IsVisible = false;

        _stageVersion = -1;
        _activeInteractionScope = PonderInteractionScope.None;
        AnchorFocus.Clear();
        GuideLayer.Clear();
        ViewTools.Child = null;
        _fixtures = null;
    }

    void Cleanup() {
        Motion.PreferenceChanged -= OnMotionPreferenceChanged;
        _timer.Stop();
        _clock.Stop();
        DetachRunner();
        DisposeSandbox();
    }
}
