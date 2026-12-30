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

    [Fact]
    public async Task NestedBrushFieldsMergeAndGradientStopsRoundTripAsOrdinaryObjects() {
        var result = await Run("""
            const clock = scene.create('clock');
            const font = clock.modifier('typography',{fontWeight:'light',foreground:{kind:'solid', color:'#FFFFF2E3'}});
            font.set({foreground:{opacity:0.7}});
            const shape = scene.create('shape',{fill:{kind:'linear',start:{x:0,y:0},end:{x:1,y:1},
              stops:[{offset:0,color:'#101A39'},{offset:1,color:'#EC9194'}]}});
            return [font.owned('foreground').get('color'),shape.get('fill').stops.length];
            """);
        Assert.Equal("#FFFFF2E3", result.GetProperty("result")[0].GetString());
        Assert.Equal(2, result.GetProperty("result")[1].GetInt32());
        var shape = Assert.IsType<Desuwa.CorePlugin.Elements.Shape.ShapeElement>(Root.Children[1]);
        var stops = shape.FillModel.Stops.Items;
        Assert.NotNull(stops[0].Id);
        Assert.NotEqual(stops[0].Id, stops[1].Id);
        var query = await Run("""
            const fg = scene.elements('clock')[0].modifiers[0].get('foreground');
            const fill = scene.elements('shape')[0].owned('fill');
            return [fg.kind,fg.opacity,fill.get('stops')[1].offset,fill.get('end').x];
            """, false);
        Assert.Equal("[\"solid\",0.7,1,1]", query.GetProperty("result").GetRawText());
        var revision = _live.Revision;
        await Assert.ThrowsAnyAsync<Exception>(() => Run("""
            scene.elements('clock')[0].rename('should roll back');
            scene.elements('shape')[0].set({fill:{stops:[{offset:0.8},{offset:0.2}]}});
            """));
        Assert.NotEqual("should roll back", Root.Children[0].Name);
        Assert.Equal(revision, _live.Revision);
        Assert.Same(stops, shape.FillModel.Stops.Items);
        await Run("scene.elements('shape')[0].owned('fill').set({stops:[{offset:0},{offset:.25},{offset:1}]});");
        Assert.Equal(3, shape.FillModel.Stops.Items.Count);
        _workspace.Replay(false);
        Assert.Same(stops[0], shape.FillModel.Stops.Items[0]);
    }

    [Fact]
    public async Task ReplaceTextIsLiteralAndPreservesMultilineUnicodeAndHistory() {
        await Run("scene.create('skia-shader',{preset:'custom',customSksl:'// 夜色\\r\\nwave-.5; // waveX5'});");
        var change = await Run("""
            const shader = scene.elements()[0];
            shader.replaceText('customSksl',{find:'wave-.5',replace:'wave-.45 /* $& */'});
            return shader.get('customSksl');
            """);
        var query = await Run("return scene.elements()[0].get('customSksl');", false);
        Assert.Equal("// 夜色\r\nwave-.45 /* $& */; // waveX5", query.GetProperty("result").GetString());
        Assert.Equal(change.GetProperty("result").GetString(), query.GetProperty("result").GetString());
        _workspace.Replay(false);
        var shader = Assert.IsType<Desuwa.CorePlugin.Elements.SkiaShader.SkiaShaderElement>(Root.Children[0]);
        Assert.Equal("// 夜色\r\nwave-.5; // waveX5", shader.CustomSksl);
    }

    [Theory]
    [InlineData("scene.create('skia-shader',{customSksl:'aaa'}).replaceText('customSksl',{find:'aa',replace:'x'});", true)]
    [InlineData("scene.create('clock').replaceText('format',{find:'',replace:'x'});", true)]
    [InlineData("scene.create('clock',{format:'HH:mm'}).replaceText('format',{find:'xx',replace:'y'});", true)]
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
