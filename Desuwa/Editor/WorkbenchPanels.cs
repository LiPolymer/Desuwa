using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia.Controls;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal enum WorkbenchRegion { Left, Right, Bottom, Overlay }

internal sealed record WorkbenchPanelContext(SceneSession Session, EditorWorkspace Workspace, CancellationToken Lifetime);

// A panel ID describes the role, not the current selection. Each mount belongs to
// exactly one document and owns its binding, never the surrounding document.
internal sealed class WorkbenchPanel : IDisposable {
    readonly CancellationTokenSource _lifetime = new();
    readonly IDisposable? _binding;
    bool _disposed;
    internal string Id { get; }
    internal string Title { get; }
    internal Control Content { get; }

    internal WorkbenchPanel(string id, string title, SceneSession session,
        EditorWorkspace workspace, Func<WorkbenchPanelContext, (Control Content, IDisposable? Binding)> create) {
        Id = id;
        Title = title;
        try {
            (Content, _binding) = create(new(session, workspace, _lifetime.Token));
        } catch {
            _lifetime.Cancel();
            _lifetime.Dispose();
            throw;
        }
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        try { _lifetime.Cancel(); }
        finally {
            _lifetime.Dispose();
            _binding?.Dispose();
        }
    }
}

internal sealed partial class SceneWorkbench {
    readonly Dictionary<WorkbenchRegion, WorkbenchPanel> _panels = [];

    internal void Present(string id, string title, WorkbenchRegion region,
        Func<WorkbenchPanelContext, (Control Content, IDisposable? Binding)> create) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_session == null || Workspace == null) throw new InvalidOperationException("No document mounted.");
        foreach (var (area, current) in _panels)
            if (area != region && current.Id == id) throw new InvalidOperationException($"Panel '{id}' is already mounted.");
        ClosePanel(region);
        var panel = new WorkbenchPanel(id, title, _session, Workspace, create);
        _panels.Add(region, panel);
        switch (region) {
            case WorkbenchRegion.Left:
                TreeTitle.Text = panel.Title;
                TreeHost.Child = panel.Content;
                break;
            case WorkbenchRegion.Right:
                InspectorTitle.Text = panel.Title;
                RightHost.Child = panel.Content;
                break;
            case WorkbenchRegion.Bottom: BottomHost.Child = panel.Content; break;
            case WorkbenchRegion.Overlay: FixtureLayer.Children.Add(panel.Content); break;
        }
    }

    internal void ClosePanel(WorkbenchRegion region) {
        if (!_panels.Remove(region, out var panel)) return;
        if (region == WorkbenchRegion.Right) ClosePanel(WorkbenchRegion.Overlay);
        if (panel.Content.IsKeyboardFocusWithin) _owner?.FocusManager?.Focus(null);
        switch (region) {
            case WorkbenchRegion.Left: TreeHost.Child = null; break;
            case WorkbenchRegion.Right: RightHost.Child = null; break;
            case WorkbenchRegion.Bottom: BottomHost.Child = null; break;
            case WorkbenchRegion.Overlay: FixtureLayer.Children.Remove(panel.Content); break;
        }
        panel.Dispose();
    }
}
