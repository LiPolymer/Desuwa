using System;
using System.Collections.Generic;
using Avalonia;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

internal enum PonderPlaybackState {
    Playing,
    Paused,
    Interacting,
    InteractionHeld,
    Completed
}

internal sealed record PonderTipState(string Title, string Body, Element? Anchor, PonderTipPlacement Placement);
internal sealed record PonderFieldFocusState(IDrivable Target, string FieldId, string? Prompt);
internal sealed record PonderInteractionState(string Hint, PonderInteractionScope Scope, double RemainingSeconds, double TotalSeconds, bool IsHeld);

internal sealed record PonderProgressSnapshot(
    PonderPlaybackState State,
    int SectionIndex,
    double SectionProgress,
    double ElapsedSeconds,
    double TotalSeconds);

/// <summary>Deterministic storyboard engine for <see cref="PonderDefinition"/>. Runs independently of Avalonia UI threads for testability.</summary>
internal sealed class PonderRunner {
    readonly PonderDefinition _definition;
    readonly List<double> _sectionStartTimes = [];

    PonderScene _scene = null!;
    int _sectionIndex;
    int _stepIndex;
    double _stepElapsed;
    bool _stepStarted;
    Point _pointerOrigin = new(0.5, 0.5);
    readonly Dictionary<PonderFixture, PonderDock> _fixtures = [];
    readonly List<PonderGuide> _guides = [];
    internal IReadOnlyDictionary<PonderFixture, PonderDock> Fixtures => _fixtures;
    internal IReadOnlyList<PonderGuide> Guides => _guides;
    internal NativeHandlesStep? Handles { get; private set; }
    internal PonderAnchor? FocusAnchor { get; private set; }
    internal string? AnchorCaption { get; private set; }
    internal PonderAction? FieldAction { get; private set; }
    internal PonderAnchor? PointerAnchor { get; private set; }
    internal PonderAnchor? PointerFrom { get; private set; }
    internal double PointerFraction { get; private set; }
    internal int StageVersion { get; private set; }

    PonderPlaybackState _state = PonderPlaybackState.Playing;
    double _interactionRemaining;
    double _interactionTotal;
    AllowInteractionStep? _activeInteraction;

    public PonderRunner(PonderDefinition definition) {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        RebuildAndAdvanceTo(0, 0, startPlaying: true);
    }

    public PonderDefinition Definition => _definition;
    public PonderScene Scene => _scene;
    public PonderPlaybackState State => _state;
    /// <summary>When true during <see cref="PonderPlaybackState.Interacting"/>, the auto-resume countdown pauses so active drags are not interrupted.</summary>
    public bool IsUserInteracting { get; set; }
    public int SectionIndex => Math.Clamp(_sectionIndex, 0, Math.Max(0, _scene.Sections.Count - 1));
    public IDrivable? InspectTarget { get; private set; }
    public string? InspectTitle { get; private set; }
    public Element? FocusedElement { get; private set; }
    public PonderFieldFocusState? FocusedField { get; private set; }
    public PonderTipState? Tip { get; private set; }
    public Point? Pointer { get; private set; }
    public PonderInteractionState? Interaction { get; private set; }

    public event Action<PonderScene>? SceneRebuilt;
    public event Action<IDrivable?, string?>? InspectTargetChanged;
    public event Action<Element?>? ElementFocusChanged;
    public event Action<PonderFieldFocusState?>? FieldFocusChanged;
    public event Action<PonderTipState?>? TipChanged;
    public event Action<Point?>? PointerChanged;
    public event Action<PonderInteractionState?>? InteractionChanged;
    public event Action<PonderProgressSnapshot>? ProgressChanged;
    internal event Action? GoalReached;
    internal bool IsSeeking { get; private set; }

    public void TogglePause() {
        switch (_state) {
            case PonderPlaybackState.Playing:
                _state = PonderPlaybackState.Paused;
                EmitProgress();
                break;
            case PonderPlaybackState.Paused:
                _state = PonderPlaybackState.Playing;
                EmitProgress();
                break;
            case PonderPlaybackState.Interacting:
            case PonderPlaybackState.InteractionHeld:
                ResumeInteraction();
                break;
            case PonderPlaybackState.Completed:
                Replay();
                break;
        }
    }

    public void Pause() {
        if (_state == PonderPlaybackState.Playing) {
            _state = PonderPlaybackState.Paused;
            EmitProgress();
        }
    }

    public void Play() {
        if (_state == PonderPlaybackState.Paused) {
            _state = PonderPlaybackState.Playing;
            EmitProgress();
        } else if (_state == PonderPlaybackState.Completed) {
            Replay();
        }
    }

    public void HoldInteraction() {
        if (_state != PonderPlaybackState.Interacting || _activeInteraction is not { Completed: null })
            return;
        _state = PonderPlaybackState.InteractionHeld;
        Interaction = new PonderInteractionState(
            _activeInteraction.Hint,
            _activeInteraction.Scope,
            _interactionRemaining,
            _interactionTotal,
            IsHeld: true);
        InteractionChanged?.Invoke(Interaction);
        EmitProgress();
    }

    public void ResumeInteraction() {
        if (_state is not (PonderPlaybackState.Interacting or PonderPlaybackState.InteractionHeld))
            return;
        // A final exercise hands the live example to the learner, including edits made
        // during a countdown or before pressing Skip. Only later steps need a reset.
        if (_sectionIndex + 1 == _scene.Sections.Count && _stepIndex + 1 == _scene.Sections[_sectionIndex].Steps.Count) {
            _activeInteraction = null;
            Interaction = null;
            _state = PonderPlaybackState.Completed;
            InteractionChanged?.Invoke(null);
            EmitProgress();
            return;
        }
        // Restore scripted values deterministically by rebuilding and fast-forwarding right past this interaction step.
        int nextSection = _sectionIndex;
        int nextStep = _stepIndex + 1;
        RebuildAndAdvanceTo(nextSection, nextStep, startPlaying: true);
    }

    public void PreviousSection() =>
        SeekToSection(Math.Max(0, SectionIndex - 1));

    public void NextSection() {
        if (SectionIndex + 1 < _scene.Sections.Count)
            SeekToSection(SectionIndex + 1);
    }

    public void Replay() => RebuildAndAdvanceTo(0, 0, startPlaying: true);

    public void SeekToSection(int sectionIndex) {
        int clamped = Math.Clamp(sectionIndex, 0, Math.Max(0, _scene.Sections.Count - 1));
        IsSeeking = true;
        try { RebuildAndAdvanceTo(clamped, 0, startPlaying: true); }
        finally { IsSeeking = false; }
    }

    public void Tick(TimeSpan delta) {
        double dt = delta.TotalSeconds;
        if (!double.IsFinite(dt) || dt <= 0)
            return;

        if (_state == PonderPlaybackState.Interacting && _activeInteraction != null) {
            if (IsUserInteracting)
                return;
            if (_activeInteraction.Completed is { } completed) {
                if (!completed()) return;
                ResumeInteraction();
                GoalReached?.Invoke();
                return;
            }
            _interactionRemaining = Math.Max(0, _interactionRemaining - dt);
            _stepElapsed = Math.Min(_interactionTotal, _interactionTotal - _interactionRemaining);
            if (_interactionRemaining <= 0) {
                ResumeInteraction();
                return;
            }
            Interaction = new PonderInteractionState(
                _activeInteraction.Hint,
                _activeInteraction.Scope,
                _interactionRemaining,
                _interactionTotal,
                IsHeld: false);
            InteractionChanged?.Invoke(Interaction);
            EmitProgress();
            return;
        }

        if (_state != PonderPlaybackState.Playing)
            return;

        double remaining = dt;
        const int maxInstantIterations = 512;
        int guard = 0;

        while (remaining >= 0 && _state == PonderPlaybackState.Playing && guard++ < maxInstantIterations) {
            NormalizePosition();
            if (_sectionIndex >= _scene.Sections.Count) {
                _state = PonderPlaybackState.Completed;
                EmitProgress();
                return;
            }

            var step = _scene.Sections[_sectionIndex].Steps[_stepIndex];
            if (step is AllowInteractionStep interaction) {
                EnterInteraction(interaction);
                return;
            }

            if (step.Duration <= 0) {
                ExecuteInstantStep(step);
                AdvanceStep();
                continue;
            }

            if (!_stepStarted) {
                BeginTimedStep(step);
                _stepStarted = true;
            }

            double needed = step.Duration - _stepElapsed;
            if (remaining < needed) {
                _stepElapsed += remaining;
                ApplyTimedStep(step, _stepElapsed);
                EmitProgress();
                return;
            }

            remaining -= needed;
            _stepElapsed = step.Duration;
            ApplyTimedStep(step, step.Duration);
            AdvanceStep();
        }

        EmitProgress();
    }

    public PonderProgressSnapshot GetProgress() {
        double total = _scene.TotalDuration;
        if (_state == PonderPlaybackState.Completed || _sectionIndex >= _scene.Sections.Count) {
            return new PonderProgressSnapshot(
                _state,
                Math.Max(0, _scene.Sections.Count - 1),
                1,
                total,
                total);
        }

        var section = _scene.Sections[_sectionIndex];
        double inSection = 0;
        for (int i = 0; i < _stepIndex && i < section.Steps.Count; i++)
            inSection += section.Steps[i].Duration;
        inSection += Math.Min(_stepElapsed, _stepIndex < section.Steps.Count ? section.Steps[_stepIndex].Duration : 0);

        double sectionProgress = section.Duration > 0 ? Math.Clamp(inSection / section.Duration, 0, 1) : 1;
        double elapsed = _sectionStartTimes[_sectionIndex] + inSection;
        return new PonderProgressSnapshot(_state, _sectionIndex, sectionProgress, Math.Clamp(elapsed, 0, total), total);
    }

    void RebuildAndAdvanceTo(int targetSection, int targetStep, bool startPlaying) {
        _scene = _definition.Build();
        _fixtures.Clear();
        _guides.Clear();
        Handles = null;
        FocusAnchor = PointerAnchor = PointerFrom = null;
        PointerFraction = 0;
        IsUserInteracting = false;
        StageVersion++;
        _sectionStartTimes.Clear();
        double acc = 0;
        for (int i = 0; i < _scene.Sections.Count; i++) {
            _sectionStartTimes.Add(acc);
            acc += _scene.Sections[i].Duration;
        }

        InspectTarget = _scene.InitialInspectTarget;
        InspectTitle = _scene.InitialInspectTitle;
        FocusedElement = null;
        FocusedField = null;
        FieldAction = null;
        AnchorCaption = null;
        Tip = null;
        Pointer = null;
        Interaction = null;
        _activeInteraction = null;
        _interactionRemaining = 0;
        _interactionTotal = 0;
        _pointerOrigin = new Point(0.5, 0.5);
        _stepElapsed = 0;
        _stepStarted = false;

        // Fast-forward every step before (targetSection, targetStep) to establish deterministic scripted state.
        for (int s = 0; s < _scene.Sections.Count && s <= targetSection; s++) {
            var steps = _scene.Sections[s].Steps;
            int limit = s == targetSection ? Math.Min(targetStep, steps.Count) : steps.Count;
            for (int k = 0; k < limit; k++)
                FastForwardStep(steps[k]);
        }

        _sectionIndex = targetSection;
        _stepIndex = targetStep;
        NormalizePosition();

        _state = _sectionIndex >= _scene.Sections.Count
            ? PonderPlaybackState.Completed
            : startPlaying ? PonderPlaybackState.Playing : PonderPlaybackState.Paused;

        // Execute leading 0-duration setup steps on the destination section immediately so initial frame isn't blank.
        if (_state == PonderPlaybackState.Playing) {
            int guard = 0;
            while (_sectionIndex < _scene.Sections.Count && guard++ < 128) {
                var step = _scene.Sections[_sectionIndex].Steps[_stepIndex];
                if (step is AllowInteractionStep interaction) {
                    SceneRebuilt?.Invoke(_scene);
                    EmitAllState();
                    EnterInteraction(interaction);
                    return;
                }
                if (step.Duration > 0)
                    break;
                FastForwardStep(step);
                AdvanceStep();
                NormalizePosition();
            }
            if (_sectionIndex >= _scene.Sections.Count)
                _state = PonderPlaybackState.Completed;
        }

        SceneRebuilt?.Invoke(_scene);
        EmitAllState();
    }

    void EmitAllState() {
        InspectTargetChanged?.Invoke(InspectTarget, InspectTitle);
        ElementFocusChanged?.Invoke(FocusedElement);
        FieldFocusChanged?.Invoke(FocusedField);
        TipChanged?.Invoke(Tip);
        PointerChanged?.Invoke(Pointer);
        InteractionChanged?.Invoke(Interaction);
        EmitProgress();
    }

    void EmitProgress() => ProgressChanged?.Invoke(GetProgress());

    void NormalizePosition() {
        while (_sectionIndex < _scene.Sections.Count && _stepIndex >= _scene.Sections[_sectionIndex].Steps.Count) {
            _sectionIndex++;
            _stepIndex = 0;
            _stepElapsed = 0;
            _stepStarted = false;
        }
    }

    void AdvanceStep() {
        _stepIndex++;
        _stepElapsed = 0;
        _stepStarted = false;
    }

    void EnterInteraction(AllowInteractionStep step) {
        _activeInteraction = step;
        FieldAction = null;
        _interactionTotal = step.Duration;
        _interactionRemaining = step.Duration;
        _stepElapsed = 0;
        _stepStarted = true;
        _state = PonderPlaybackState.Interacting;
        // Clear simulated pointer so real user mouse takes over cleanly.
        if (Pointer != null || PointerAnchor != null) {
            PointerAnchor = PointerFrom = null;
            Pointer = null;
            PointerChanged?.Invoke(null);
        }
        Interaction = new PonderInteractionState(step.Hint, step.Scope, _interactionRemaining, _interactionTotal, IsHeld: false);
        InteractionChanged?.Invoke(Interaction);
        EmitProgress();
    }

    void FastForwardStep(PonderStep step) {
        if (step is AllowInteractionStep) {
            PointerAnchor = PointerFrom = null;
            Pointer = null;
            return;
        }
        if (step.Duration <= 0) {
            ExecuteInstantStep(step, notify: false);
            return;
        }
        BeginTimedStep(step, notify: false);
        ApplyTimedStep(step, step.Duration, notify: false);
    }

    void ExecuteInstantStep(PonderStep step, bool notify = true) {
        switch (step) {
            case SetFieldStep s:
                s.Field.WriteObject(s.Target, s.Value);
                if (Matches(s.Target, s.Field.Id))
                    FieldAction = new(s, PonderAction.Describe(s.Field, null, s.Value, s.Label, false));
                break;
            case AnimateFieldStep a:
                a.Apply(1);
                DescribeAnimation(a, 1);
                break;
            case ActionStep act:
                act.Action();
                break;
            case ParallelStep p:
                foreach (var track in p.Tracks)
                    ExecuteInstantStep(track, notify);
                break;
            case InspectTargetStep ins:
                InspectTarget = ins.Target;
                InspectTitle = ins.Title;
                if (notify) InspectTargetChanged?.Invoke(InspectTarget, InspectTitle);
                break;
            case FocusElementStep fe:
                FocusedElement = fe.Element;
                if (notify) ElementFocusChanged?.Invoke(FocusedElement);
                break;
            case FocusFieldStep ff:
                FieldAction = null;
                FocusedField = ff.Target != null && ff.FieldId != null
                    ? new PonderFieldFocusState(ff.Target, ff.FieldId, ff.Prompt)
                    : null;
                if (notify) FieldFocusChanged?.Invoke(FocusedField);
                break;
            case ShowTipStep tip:
                Tip = new PonderTipState(tip.Title, tip.Body, tip.Anchor, tip.Placement);
                if (notify) TipChanged?.Invoke(Tip);
                break;
            case HideTipStep:
                Tip = null;
                if (notify) TipChanged?.Invoke(null);
                break;
            case NativeHandlesStep native:
                Handles = native.Target == null ? null : native;
                StageVersion++;
                break;
            case GuideStep guide:
                if (!guide.Visible) _guides.Remove(guide.Guide);
                else if (!_guides.Contains(guide.Guide)) _guides.Add(guide.Guide);
                StageVersion++;
                break;
            case FixtureStep fixture:
                if (fixture.Dock is { } dock) _fixtures[fixture.Fixture] = dock;
                else _fixtures.Remove(fixture.Fixture);
                StageVersion++;
                break;
            case AnchorFocusStep focus:
                FocusAnchor = focus.Anchor;
                AnchorCaption = focus.Label;
                StageVersion++;
                break;
            case AnchorPointerStep anchored:
                Pointer = null;
                PointerFrom = null;
                PointerAnchor = anchored.Anchor;
                PointerFraction = 1;
                if (notify) PointerChanged?.Invoke(null);
                break;
            case MovePointerStep mp:
                PointerAnchor = PointerFrom = null;
                Pointer = mp.TargetNormalized;
                if (notify) PointerChanged?.Invoke(Pointer);
                break;
            case LeavePointerStep:
                PointerAnchor = PointerFrom = null;
                Pointer = null;
                if (notify) PointerChanged?.Invoke(null);
                break;
        }
    }

    void BeginTimedStep(PonderStep step, bool notify = true) {
        _pointerOrigin = Pointer ?? new Point(0.5, 0.5);
        if (step is ParallelStep group) {
            foreach (var track in group.Tracks) {
                if (track.Duration <= 0) ExecuteInstantStep(track, notify);
                else ApplyTimedStep(track, 0, notify);
            }
        } else ApplyTimedStep(step, 0, notify);
    }

    bool Matches(IDrivable target, string id) => FocusedField is { } focus &&
        ReferenceEquals(focus.Target, target) && focus.FieldId == id;

    void DescribeAnimation(AnimateFieldStep step, double progress) {
        if (!Matches(step.Target, step.Field.Id)) return;
        if (!ReferenceEquals(FieldAction?.Step, step))
            FieldAction = new(step, PonderAction.Describe(step.Field, step.From, step.To, step.Label, true));
        FieldAction!.Progress = progress;
    }

    void ApplyTimedStep(PonderStep step, double elapsed, bool notify = true) {
        switch (step) {
            case AnimateFieldStep a: {
                double linear = a.Duration > 0 ? Math.Clamp(elapsed / a.Duration, 0, 1) : 1;
                a.Apply(PonderEasingMath.Evaluate(a.Easing, linear));
                DescribeAnimation(a, linear);
                break;
            }
            case AnchorPointerStep anchored: {
                if (elapsed == 0) {
                    PointerFrom = PointerAnchor ?? PonderAnchor.Stage(_pointerOrigin.X, _pointerOrigin.Y);
                    PointerAnchor = anchored.Anchor;
                    Pointer = null;
                    if (notify) PointerChanged?.Invoke(null);
                }
                PointerFraction = PonderEasingMath.Evaluate(anchored.Easing, elapsed / anchored.Duration);
                break;
            }
            case MovePointerStep mp: {
                PointerAnchor = PointerFrom = null;
                double linear = mp.Duration > 0 ? Math.Clamp(elapsed / mp.Duration, 0, 1) : 1;
                double eased = PonderEasingMath.Evaluate(mp.Easing, linear);
                Pointer = PonderInterpolator.Lerp(_pointerOrigin, mp.TargetNormalized, eased);
                if (notify) PointerChanged?.Invoke(Pointer);
                break;
            }
            case ParallelStep p:
                foreach (var track in p.Tracks)
                    if (track.Duration > 0) ApplyTimedStep(track, elapsed, notify);
                break;
        }
    }
}
