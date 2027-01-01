using System.Collections.Generic;
using Desuwa.Editor;
using Desuwa.Framework.Ponder;

namespace Desuwa.Ponder;

public partial class PonderWindow {
    bool _exploring;
    Dictionary<PonderFixture, PonderDock>? _explorationFixtures;
    bool Exploring => _runner?.State == PonderPlaybackState.Completed;

    bool EnterExploration() {
        if (!Exploring || _exploring) return false;
        _exploring = true;
        _successStart = null;
        GoalSuccess.IsVisible = false;

        OnElementFocusChanged(null);
        OnFieldFocusChanged(null);
        OnTipChanged(null);
        AnchorFocus.Clear();
        StageScope.Clear();
        InspectorScope.Clear();
        GuideLayer.Clear();
        VirtualCursor.IsVisible = false;
        if (!_activeInteractionScope.HasFlag(PonderInteractionScope.StageOnly))
            _sandboxSurface?.PreviewPointer(null);

        ApplyInteractionScope(PonderInteractionScope.StageAndInspector | PonderInteractionScope.Gizmos |
            PonderInteractionScope.Fixtures);
        Workbench.Explore();
        ViewTools.Child = Workbench.Viewport!.Toolbar;
        // Subscribe after InspectorSession so the new selection's fields exist before mounting tools.
        if (_workspace != null) _workspace.SelectionChanged += OnExplorationSelectionChanged;
        SyncExplorationFixtures(keepManual: true);
        return true;
    }

    void OnExplorationSelectionChanged() => SyncExplorationFixtures(keepManual: false);

    void SyncExplorationFixtures(bool keepManual) {
        if (_runner == null || _workspace == null || _fixtures == null) return;
        if (!keepManual && _runner.Fixtures.Count == 0 && !_fixtures.HasManual) return;
        // An inspector-backed tool lives only as long as its field. Keep standalone
        // fixtures mounted and restore bound ones when the learner reselects their owner.
        _explorationFixtures ??= [];
        _explorationFixtures.Clear();
        foreach (var (fixture, dock) in _runner.Fixtures) {
            var root = fixture;
            while (root.Parent != null) root = root.Parent;
            if (root.Target != null && (_workspace.SelectionCount != 1 ||
                InspectorSession.TargetOwner(root.Target) != _workspace.Selection[0])) continue;
            _explorationFixtures.Add(fixture, dock);
        }
        ArrangeTools();
        _fixtures.Sync(_explorationFixtures, interactive: true, allowOpen: true, keepManual: keepManual);
        RefreshClock();
    }
}
