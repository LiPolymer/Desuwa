using System.Text.Json;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.Editor;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class AuthoringScriptTests : IDisposable {
    readonly SceneSession _session;
    readonly EditorWorkspace _workspace;
    readonly LiveScene _live;
    IContainer Root => (IContainer)_session.Document.Root;

    public AuthoringScriptTests() {
        var registry = TestRegistry.CreateCore();
        _session = SceneSession.CreateIsolated(TestRegistry.CreateDocument(registry), registry, ScenePurpose.Editor);
        _workspace = new(registry, _session.History);
        _live = new(_session, _workspace, Guid.NewGuid());
    }

    public void Dispose() {
        _live.Dispose();
        _workspace.Dispose();
        _session.Dispose();
    }

    async Task<JsonElement> Run(string code, bool write = true) => JsonSerializer.SerializeToElement(
        await _live.ScriptAsync(code, write ? _live.Revision : null, () => { }, CancellationToken.None));

    [Fact]
    public async Task GeneratedHierarchyIsNativeQueryableAndOneUndoStep() {
        var report = await Run("""
            const group = scene.create('container', {name:'City clocks'});
            const alpha = scene.variable('Alpha','number',0.75);
            for (let i=0; i<60; ++i) {
                const clock = group.create('clock', {name:`City ${i}`,format:'HH:mm'});
                clock.place({left:10*i,top:20,width:180,height:60});
                clock.modifier('opacity').drive('opacity',[driver.variable(alpha)]);
                clock.set('format','HH:mm:ss');
            }
            return { group, count:group.children.length, last:group.children[59].id };
            """);
        var result = report.GetProperty("result");
        var group = Assert.Single(Root.Children);
        Assert.Equal(group.Id, result.GetProperty("group").GetGuid());
        var children = ((IContainer)group).Children;
        Assert.Equal(60, children.Count);
        var clock = Assert.IsType<ClockElement>(children[^1]);
        Assert.Equal(clock.Id, result.GetProperty("last").GetGuid());
        Assert.Equal("HH:mm:ss", clock.Format);
        var opacity = Assert.IsType<OpacityModifier>(Assert.Single(clock.Modifiers));
        Assert.Equal(Assert.Single(_session.Document.Variables).Id, Assert.Single(opacity.Drivers.Get("opacity")).VariableId);
        var query = await Run("return scene.elements('clock').filter(c=>c.name==='City 59').map(c=>c.placement.left);", false);
        Assert.Equal(590, query.GetProperty("result")[0].GetDouble());
        _workspace.Replay(false);
        Assert.Empty(Root.Children);
        Assert.Empty(_session.Document.Variables);
        _workspace.Replay(true);
        Assert.Same(group, Assert.Single(Root.Children));
    }

    [Fact]
    public async Task NewModifierCanEditItsDefaultChildBeforeFirstSerialization() {
        await Run("""
            const text = scene.create('clock').modifier('typography');
            text.owned('foreground').set({kind:'solid', color:'#FFFF7700'});
            """);
        var query = await Run("return scene.elements()[0].modifiers[0].owned('foreground').get('color');", false);
        Assert.Equal("#FFFF7700", query.GetProperty("result").GetString(), ignoreCase: true);
        _workspace.Replay(false);
        Assert.Empty(Root.Children);
    }

    [Theory]
    [InlineData("scene.create('clock'); throw new Error('no');", true)]
    [InlineData("scene.create('clock').set('bogus', 42);", true)]
    [InlineData("scene.root.rename('changed');", false)]
    [InlineData("scene.create('clock'); while(true) {}", true)]
    [InlineData("scene.create('clock'); eval('42');", true)]
    [InlineData("scene.create('clock'); return new Array(65537);", true)]
    [InlineData("for(let i=0;i<1025;i++) scene.root.rename('x');", true)]
    [InlineData("scene.create('clock'); function f(){return 1+f()} return f();", true)]
    public async Task RejectedScriptsLeaveNoHistory(string code, bool write) {
        await Assert.ThrowsAnyAsync<Exception>(() => Run(code, write));
        Assert.Empty(Root.Children);
        Assert.Equal("Root", _session.Document.Root.Name);
        Assert.False(_session.History.CanUndo);
    }

    [Fact]
    public async Task NoHostObjectsOrNetworkAndNoPhantomEdits() {
        var result = await Run("return [typeof System,typeof importNamespace,typeof require,typeof fetch,typeof process,typeof console];", false);
        Assert.All(result.GetProperty("result").EnumerateArray(), item => Assert.Equal("undefined", item.GetString()));
        Assert.False(_session.History.CanUndo);
    }

    [Fact]
    public async Task RechecksPermissionAndRevisionAfterBackgroundExecution() {
        int checks = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _live.ScriptAsync("scene.create('clock')", _live.Revision,
            () => { if (++checks == 2) throw new UnauthorizedAccessException(); }, default));
        checks = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _live.ScriptAsync("scene.root.rename('agent')", _live.Revision,
            () => { if (++checks == 2) _session.Document.Root.Name = "human"; }, default));
        Assert.Equal("human", _session.Document.Root.Name);
        Assert.Empty(Root.Children);
    }
}
