using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

public partial class PonderWindow {
    // Unlike media time this clock advances during open-ended exercises, too. A seek
    // hydrates the destination in place. Replay starts the entrance effects afresh.
    double _visualSeconds;
    double _tipStart, _interactionStart, _sectionStart;
    double _inviteStart;
    int _activeSection = -1;
    double? _successStart;
    double? _finishStart;
    readonly TranslateTransform _finishRise = new();
    Rect _fieldBox;
    PonderAction? _action;
    double _actionEnd;
    readonly TranslateTransform _tipRise = new();
    readonly TranslateTransform _hintRise = new();
    readonly TranslateTransform _labelRise = new();
    readonly ScaleTransform _ringScale = new();

    bool SnapMotion => !Motion.Enabled || _runner?.IsSeeking == true;
    double StartTime => SnapMotion ? double.NegativeInfinity : _visualSeconds;

    void ResetMotion() {
        _visualSeconds = 0;
        _exploring = false;
        _explorationFixtures = null;
        _action = null;
        _finishStart = null;
        FinishBorder.Sample(1.6);
        FinishLabel.IsVisible = false;
        _tipStart = _interactionStart = _sectionStart = double.NegativeInfinity;
        _successStart = null;
        GoalSuccess.IsVisible = false;
        _activeSection = -1;
    }

    void OnMotionPreferenceChanged() {
        if (_runner == null) return;
        if (!Motion.Enabled) {
            _tipStart = _interactionStart = _sectionStart = double.NegativeInfinity;
            UpdatePresentation();
        }
        RefreshClock();
    }

    void OnGoalReached() {
        if (!Motion.Enabled || Exploring) return;
        _successStart = _visualSeconds;
        UpdateSuccess();
        RefreshClock();
    }

    void RefreshClock() {
        bool run = IsVisible && WindowState != WindowState.Minimized && _runner != null &&
            (_runner.State is PonderPlaybackState.Playing or PonderPlaybackState.Interacting ||
             _runner.State == PonderPlaybackState.InteractionHeld && (Motion.Enabled || _fixtures?.IsMoving == true) ||
             _runner.State == PonderPlaybackState.Completed && (_finishStart.HasValue || _fixtures?.IsMoving == true ||
                 AnchorFocus.Moving || ElementFocusBox.Moving || FieldFocusBox.Moving || StageScope.Moving || InspectorScope.Moving));
        if (run == _timer.IsEnabled) return;
        if (run) {
            _clock.Restart();
            _timer.Start();
        } else {
            _timer.Stop();
            _clock.Reset();
        }
    }

    void UpdateInvitation() {
        if (_runner?.Interaction == null || _runner.IsUserInteracting || _handles?.IsDragging == true || GuideLayer.IsDragging ||
            SnapMotion || _visualSeconds < _inviteStart)
            _inviteStart = _visualSeconds;
        double elapsed = _visualSeconds - _inviteStart;
        bool inspector = _activeInteractionScope.HasFlag(PonderInteractionScope.InspectorOnly);
        bool stage = (_activeInteractionScope & ~PonderInteractionScope.InspectorOnly) != 0;
        FieldFocusBox.Invite(inspector ? elapsed : 0);
        InspectorScope.Invite(inspector && !FieldFocusBox.IsVisible ? elapsed : 0);
        AnchorFocus.Invite(stage ? elapsed : 0);
        ElementFocusBox.Invite(stage && !AnchorFocus.IsVisible ? elapsed : 0);
        StageScope.Invite(stage && !AnchorFocus.IsVisible && !ElementFocusBox.IsVisible ? elapsed : 0);
    }

    void UpdatePresentation() {
        if (_runner == null) return;
        _fixtures?.Advance(_visualSeconds, SnapMotion);
        GuideLayer.Advance(_visualSeconds, SnapMotion);
        UpdateGuides();
        UpdateAnchors();
        UpdateElementFocusOverlay();
        if (FieldFocusBox.Moving) UpdateFieldFocusOverlay();
        else if (FieldFocusBox.IsVisible) UpdateFieldBadge();
        UpdateScopeIndicators();
        UpdateInvitation();
        if (TipCard.IsVisible) Rise(TipCard, _tipRise, _tipStart, 7);
        if (InteractionBar.IsVisible) {
            Rise(InteractionBar, _hintRise, _interactionStart, 6);
            GoalHalo.Opacity = !SnapMotion && _runner.Interaction?.TotalSeconds == 0
                ? .15 + .10 * Math.Sin(_visualSeconds * Math.Tau / 2.4) : 0;
        }
        if (_activeSection >= 0 && _activeSection < _segments.Count)
            Rise(_segments[_activeSection].Label, _labelRise, _sectionStart, 4);
        if (_successStart.HasValue) UpdateSuccess();
        if (_finishStart.HasValue) UpdateFinish();
    }

    void Rise(Control view, TranslateTransform offset, double start, double distance) {
        double t = SnapMotion ? 1 : (_visualSeconds - start) * 1000 / (int)MotionDuration.Normal;
        view.Opacity = Motion.Ease(t, MotionEase.WindowEnter);
        offset.Y = distance * (1 - Motion.Ease(t, MotionEase.Spring));
    }

    void UpdateFieldBadge() {
        if (_runner == null || _focusedField == null || Exploring) return;
        var action = _runner.FieldAction;
        if (!ReferenceEquals(action, _action)) {
            _action = action;
            _actionEnd = double.PositiveInfinity;
        }
        bool practice = _runner.Interaction != null && _activeInteractionScope.HasFlag(PonderInteractionScope.InspectorOnly);
        if ((!practice && (action == null || _visualSeconds >= _actionEnd + .16)) ||
            FieldOverlay.TranslatePoint(_fieldBox.Position, BadgeOverlay) is not { } position) {
            FieldBadge.Clear();
            return;
        }
        if (!practice && action is { Progress: null or >= 1 } && double.IsPositiveInfinity(_actionEnd))
            _actionEnd = _visualSeconds + (action.Progress == null ? 1 : .45);
        FieldBadge.Sample(_focusedField, practice ? _focusedField.Prompt ?? "轮到你了 · 试着调整" : action!.Caption,
            new Rect(position, _fieldBox.Size), BadgeOverlay.Bounds.Size, _visualSeconds,
            practice ? ActionTone.Guidance : ActionTone.Demonstration, action?.Progress, SnapMotion || _snapField,
            practice ? 0 : (_visualSeconds - _actionEnd) / .16);
    }

    void UpdateFinish() {
        double elapsed = SnapMotion ? 1.6 : _visualSeconds - _finishStart!.Value;
        FinishBorder.Sample(elapsed);
        if (elapsed >= 1.6) {
            FinishLabel.IsVisible = false;
            _finishStart = null;
            return;
        }
        FinishLabel.IsVisible = true;
        double t = (elapsed - .2) / .4;
        _finishRise.Y = 14 * (1 - Motion.Ease(t, MotionEase.Spring));
        FinishLabel.Opacity = Motion.Ease(t, MotionEase.WindowEnter) * (1 - Motion.Ease((elapsed - 1.04) / .56));
    }

    void UpdateSuccess() {
        double t = (_visualSeconds - _successStart!.Value) * 1000 / (int)MotionDuration.Emphasis;
        if (SnapMotion || t >= 1) {
            _successStart = null;
            GoalSuccess.IsVisible = false;
            return;
        }
        GoalSuccess.IsVisible = true;
        GoalSuccess.Opacity = 1 - Motion.Ease((t - .48) / .52);
        _ringScale.ScaleX = _ringScale.ScaleY = .55 + .45 * Motion.Ease(t, MotionEase.WindowEnter);
        SuccessRing.Opacity = 1 - t;
    }
}
