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
internal sealed record PonderFieldFocusState(IDrivable Target, string FieldId);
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
    bool[]? _parallelInstantApplied;
    Point? _parallelPointerOrigin;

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
        if (_state != PonderPlaybackState.Interacting || _activeInteraction == null)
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
        RebuildAndAdvanceTo(clamped, 0, startPlaying: true);
    }

    public void Tick(TimeSpan delta) {
        double dt = delta.TotalSeconds;
        if (!double.IsFinite(dt) || dt <= 0)
            return;

        if (_state == PonderPlaybackState.Interacting && _activeInteraction != null) {
            if (IsUserInteracting)
                return;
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
        Tip = null;
        Pointer = null;
        Interaction = null;
        _activeInteraction = null;
        _interactionRemaining = 0;
        _interactionTotal = 0;
        _pointerOrigin = new Point(0.5, 0.5);
        _stepElapsed = 0;
        _stepStarted = false;
        _parallelInstantApplied = null;
        _parallelPointerOrigin = null;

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
            _parallelInstantApplied = null;
        }
    }

    void AdvanceStep() {
        _stepIndex++;
        _stepElapsed = 0;
        _stepStarted = false;
        _parallelInstantApplied = null;
        _parallelPointerOrigin = null;
    }

    void EnterInteraction(AllowInteractionStep step) {
        _activeInteraction = step;
        _interactionTotal = step.Duration;
        _interactionRemaining = step.Duration;
        _stepElapsed = 0;
        _stepStarted = true;
        _state = PonderPlaybackState.Interacting;
        // Clear simulated pointer so real user mouse takes over cleanly.
        if (Pointer != null) {
            Pointer = null;
            PointerChanged?.Invoke(null);
        }
        Interaction = new PonderInteractionState(step.Hint, step.Scope, _interactionRemaining, _interactionTotal, IsHeld: false);
        InteractionChanged?.Invoke(Interaction);
        EmitProgress();
    }

    void FastForwardStep(PonderStep step) {
        switch (step) {
            case SetFieldStep s:
                s.Field.WriteObject(s.Target, s.Value);
                break;
            case AnimateFieldStep a:
                a.Apply(1);
                break;
            case ActionStep act:
                act.Action();
                break;
            case ParallelStep p:
                foreach (var track in p.Tracks)
                    FastForwardStep(track);
                break;
            case InspectTargetStep ins:
                InspectTarget = ins.Target;
                InspectTitle = ins.Title;
                break;
            case FocusElementStep fe:
                FocusedElement = fe.Element;
                break;
            case FocusFieldStep ff:
                FocusedField = ff.Target != null && ff.FieldId != null
                    ? new PonderFieldFocusState(ff.Target, ff.FieldId)
                    : null;
                break;
            case ShowTipStep tip:
                Tip = new PonderTipState(tip.Title, tip.Body, tip.Anchor, tip.Placement);
                break;
            case HideTipStep:
                Tip = null;
                break;
            case MovePointerStep mp:
                Pointer = mp.TargetNormalized;
                break;
            case LeavePointerStep:
                Pointer = null;
                break;
            case IdleStep:
            case AllowInteractionStep:
                break;
        }
    }

    void ExecuteInstantStep(PonderStep step) {
        switch (step) {
            case SetFieldStep s:
                s.Field.WriteObject(s.Target, s.Value);
                break;
            case AnimateFieldStep a:
                a.Apply(1);
                break;
            case ActionStep act:
                act.Action();
                break;
            case ParallelStep p:
                foreach (var track in p.Tracks)
                    ExecuteInstantStep(track);
                break;
            case InspectTargetStep ins:
                InspectTarget = ins.Target;
                InspectTitle = ins.Title;
                InspectTargetChanged?.Invoke(InspectTarget, InspectTitle);
                break;
            case FocusElementStep fe:
                FocusedElement = fe.Element;
                ElementFocusChanged?.Invoke(FocusedElement);
                break;
            case FocusFieldStep ff:
                FocusedField = ff.Target != null && ff.FieldId != null
                    ? new PonderFieldFocusState(ff.Target, ff.FieldId)
                    : null;
                FieldFocusChanged?.Invoke(FocusedField);
                break;
            case ShowTipStep tip:
                Tip = new PonderTipState(tip.Title, tip.Body, tip.Anchor, tip.Placement);
                TipChanged?.Invoke(Tip);
                break;
            case HideTipStep:
                Tip = null;
                TipChanged?.Invoke(null);
                break;
            case MovePointerStep mp:
                Pointer = mp.TargetNormalized;
                PointerChanged?.Invoke(Pointer);
                break;
            case LeavePointerStep:
                Pointer = null;
                PointerChanged?.Invoke(null);
                break;
        }
    }

    void BeginTimedStep(PonderStep step) {
        switch (step) {
            case AnimateFieldStep a:
                a.Apply(0);
                break;
            case MovePointerStep:
                _pointerOrigin = Pointer ?? new Point(0.5, 0.5);
                Pointer = _pointerOrigin;
                PointerChanged?.Invoke(Pointer);
                break;
            case ParallelStep p:
                _parallelInstantApplied = new bool[p.Tracks.Count];
                _parallelPointerOrigin = Pointer ?? new Point(0.5, 0.5);
                for (int i = 0; i < p.Tracks.Count; i++) {
                    var track = p.Tracks[i];
                    if (track.Duration <= 0) {
                        ExecuteInstantStep(track);
                        _parallelInstantApplied[i] = true;
                    } else if (track is AnimateFieldStep a) {
                        a.Apply(0);
                    }
                }
                break;
        }
    }

    void ApplyTimedStep(PonderStep step, double elapsed) {
        switch (step) {
            case AnimateFieldStep a: {
                double linear = a.Duration > 0 ? Math.Clamp(elapsed / a.Duration, 0, 1) : 1;
                a.Apply(PonderEasingMath.Evaluate(a.Easing, linear));
                break;
            }
            case MovePointerStep mp: {
                double linear = mp.Duration > 0 ? Math.Clamp(elapsed / mp.Duration, 0, 1) : 1;
                double eased = PonderEasingMath.Evaluate(mp.Easing, linear);
                Pointer = PonderInterpolator.Lerp(_pointerOrigin, mp.TargetNormalized, eased);
                PointerChanged?.Invoke(Pointer);
                break;
            }
            case ParallelStep p: {
                for (int i = 0; i < p.Tracks.Count; i++) {
                    var track = p.Tracks[i];
                    if (_parallelInstantApplied != null && _parallelInstantApplied[i])
                        continue;
                    if (track.Duration <= 0) {
                        ExecuteInstantStep(track);
                        if (_parallelInstantApplied != null)
                            _parallelInstantApplied[i] = true;
                    } else if (track is AnimateFieldStep a) {
                        double linear = Math.Clamp(elapsed / a.Duration, 0, 1);
                        a.Apply(PonderEasingMath.Evaluate(a.Easing, linear));
                    } else if (track is MovePointerStep mp) {
                        double linear = Math.Clamp(elapsed / mp.Duration, 0, 1);
                        double eased = PonderEasingMath.Evaluate(mp.Easing, linear);
                        Pointer = PonderInterpolator.Lerp(_parallelPointerOrigin ?? new Point(0.5, 0.5), mp.TargetNormalized, eased);
                        PointerChanged?.Invoke(Pointer);
                    }
                }
                break;
            }
        }
    }
}
