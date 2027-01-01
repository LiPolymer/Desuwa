using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.Ponder;

public partial class PonderWindow {
    // Unlike media time this clock advances during open-ended exercises, too. A seek
    // hydrates the destination in place. Replay starts the entrance effects afresh.
    double _visualSeconds;
    double _tipStart, _interactionStart, _sectionStart;
    int _activeSection = -1;
    double? _successStart;
    readonly TranslateTransform _tipRise = new();
    readonly TranslateTransform _hintRise = new();
    readonly TranslateTransform _labelRise = new();
    readonly ScaleTransform _ringScale = new();

    bool SnapMotion => !Motion.Enabled || _runner?.IsSeeking == true;
    double StartTime => SnapMotion ? double.NegativeInfinity : _visualSeconds;

    void ResetMotion() {
        _visualSeconds = 0;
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
        if (!Motion.Enabled) return;
        _successStart = _visualSeconds;
        UpdateSuccess();
        RefreshClock();
    }

    void RefreshClock() {
        bool run = IsVisible && WindowState != WindowState.Minimized && _runner != null &&
            (_runner.State is PonderPlaybackState.Playing or PonderPlaybackState.Interacting ||
             _runner.State == PonderPlaybackState.InteractionHeld && (Motion.Enabled || _fixtures?.IsMoving == true) ||
             _runner.State == PonderPlaybackState.Completed && (_successStart.HasValue || _fixtures?.IsMoving == true ||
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

    void UpdatePresentation() {
        if (_runner == null) return;
        _fixtures?.Advance(_visualSeconds, SnapMotion);
        GuideLayer.Advance(_visualSeconds, SnapMotion);
        UpdateGuides();
        UpdateAnchors();
        UpdateElementFocusOverlay();
        if (FieldFocusBox.Moving) UpdateFieldFocusOverlay();
        UpdateScopeIndicators();
        if (TipCard.IsVisible) Rise(TipCard, _tipRise, _tipStart, 7);
        if (InteractionBar.IsVisible) {
            Rise(InteractionBar, _hintRise, _interactionStart, 6);
            GoalHalo.Opacity = !SnapMotion && _runner.Interaction?.TotalSeconds == 0
                ? .15 + .10 * Math.Sin(_visualSeconds * Math.Tau / 2.4) : 0;
        }
        if (_activeSection >= 0 && _activeSection < _segments.Count)
            Rise(_segments[_activeSection].Label, _labelRise, _sectionStart, 4);
        if (_successStart.HasValue) UpdateSuccess();
    }

    void Rise(Control view, TranslateTransform offset, double start, double distance) {
        double t = SnapMotion ? 1 : (_visualSeconds - start) * 1000 / (int)MotionDuration.Normal;
        view.Opacity = Motion.Ease(t, MotionEase.WindowEnter);
        offset.Y = distance * (1 - Motion.Ease(t, MotionEase.Spring));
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
