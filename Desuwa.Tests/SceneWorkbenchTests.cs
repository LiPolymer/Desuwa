using Avalonia;
using Avalonia.Controls;
using Desuwa.Editor;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class SceneWorkbenchTests {
    [Fact]
    public void NarrowViewAndTemporaryLessonRevealPreservePreferredLayout() {
        var directory = Directory.CreateTempSubdirectory("workbench-");
        try {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("0,0,*,12,412") };
            var left = new Border();
            var right = new Border();
            void Resize(int width) {
                grid.Measure(new Size(width, 600));
                grid.Arrange(new Rect(0, 0, width, 600));
            }
            WorkbenchLayout Open(string kind) => new(grid, left, right, kind, () => { }, directory.FullName);
            using (var layout = Open("ponder")) {
                layout.LeftVisible = true;
                Resize(1300);
                grid.ColumnDefinitions[0].Width = new GridLength(278);
                grid.ColumnDefinitions[4].Width = new GridLength(465);
                Resize(760);
                Assert.False(left.IsVisible);
                Assert.True(right.IsVisible);
                Resize(1300);
                Assert.True(left.IsVisible);
                Assert.Equal(278, grid.ColumnDefinitions[0].Width.Value);
                Assert.Equal(465, grid.ColumnDefinitions[4].Width.Value);
                layout.RightVisible = false;
                layout.ShowInspector();
                Assert.True(right.IsVisible);
            }
            using (var reopened = Open("ponder")) {
                Assert.True(left.IsVisible);
                Assert.False(right.IsVisible);
                Assert.Equal(278, grid.ColumnDefinitions[0].Width.Value);
            }
            using var independent = Open("sample");
            Assert.True(right.IsVisible);
            Assert.Equal(412, grid.ColumnDefinitions[4].Width.Value);
        } finally { directory.Delete(true); }
    }

    sealed class DocumentBinding(WorkbenchPanelContext context) : IDisposable {
        public int Releases { get; private set; }
        public void Dispose() {
            Assert.True(context.Lifetime.IsCancellationRequested);
            Releases++;
        }
    }

    [Fact]
    public void ClosingPanelCancelsItsTasksOnceAndLeavesBorrowedHistoryActive() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
        using var workspace = new EditorWorkspace(registry, session.History);
        DocumentBinding? binding = null;
        var panel = new WorkbenchPanel("selection", "选区", session, workspace, context =>
            (new Border(), binding = new DocumentBinding(context)));
        panel.Dispose();
        panel.Dispose();
        Assert.Equal(1, binding!.Releases);
        Assert.False(session.History.CanUndo);
        doc.Root.Name = "Edited";
        workspace.Replay(false);
        Assert.Equal("Root", doc.Root.Name);
    }
}
