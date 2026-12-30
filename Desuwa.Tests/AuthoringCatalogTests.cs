using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Desuwa.CorePlugin.Elements.Media;
using Desuwa.CorePlugin.Elements.SkiaShader;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class AuthoringCatalogTests {
    sealed class DiagnosticView : Border, IRuntimeDiagnosticProvider {
        public IEnumerable<RuntimeDiagnostic> GetDiagnostics() => throw new InvalidOperationException("private error detail");
    }

    sealed class Widgets : IPlugin {
        public string Id => "widgets";
        public void Register(PluginBuilder builder) {
            builder.Model<GenChildModel>();
            builder.Element<GenOwnedElement, DiagnosticView>().Icon(static () => new Border())
                .AuthoringHelp("alt accepts a nested value or null");
        }
    }

    static PluginRegistry Registry() {
        var loader = new PluginLoader();
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(new Desuwa.CorePlugin.CorePlugin());
        loader.Load(new Widgets());
        return loader.Registry;
    }

    [Fact]
    public void BatchIncludesNativeChoicesPlacementSemanticsAndPluginProvidedHelp() {
        var registry = Registry();
        var types = new[] { "free", "typography", "skia-shader", "widgets:gen-owned-elem" };
        var compact = Assert.IsType<string>(Catalog.Describe(registry, null, types, null));
        Assert.Contains("relativeX", compact);
        Assert.Contains("\"light\"", compact);
        Assert.Contains("foreground:desuwa.core:brush", compact);
        Assert.Contains("iMouse", compact);
        Assert.Contains("widgets:gen-child[]", compact);
        Assert.Contains("alt accepts a nested value or null", compact);
        var full = JsonSerializer.SerializeToElement(Catalog.Describe(registry, null, types, "full"), JsonSerializerOptions.Web);
        Assert.Equal(types.Length, full.GetArrayLength());
        Assert.Equal("foreground", full[1].GetProperty("owned")[0].GetString());
        Assert.Contains(full[1].GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("id").GetString() == "fontWeight")
            .GetProperty("choices").EnumerateArray(), c => c.GetProperty("id").GetString() == "light");
        Assert.True(compact.Length < full.GetRawText().Length);
        Assert.Throws<ArgumentException>(() => Catalog.Describe(registry, null, [], null));
        Assert.Throws<ArgumentException>(() => Catalog.Describe(registry, null, Enumerable.Repeat("clock", 33).ToArray(), null));
        Assert.Throws<ArgumentException>(() => Catalog.Describe(registry, "clock", types, null));
        Assert.Throws<ArgumentException>(() => Catalog.Describe(registry, "clock", null, "typo"));
        Assert.Contains("missing", Assert.Throws<ArgumentException>(() => Catalog.Describe(registry, null, ["clock", "missing"], null)).Message);
    }

    [Fact]
    public void PluginSlotRetainsItsIdentityUntilExplicitClearAndListsReplaceInOrder() {
        var registry = Registry();
        var document = TestRegistry.CreateDocument(registry);
        var edit = new PatchExecutor(document, registry);
        JsonObject Op(string json) => JsonNode.Parse(json)!.AsObject();
        edit.ApplyBatch([Op("""
            {"op":"createElement","type":"widgets:gen-owned-elem","parent":"root","as":"$item",
             "fields":{"primary":{"value":21},"alt":{"$type":"widgets:gen-child","value":42},"items":[{"value":4},{"value":2}]}}
            """)]);
        var model = Assert.IsType<GenOwnedElement>(Assert.Single(((IContainer)document.Root).Children));
        Assert.Equal(21, model.Primary.Value);
        Assert.Equal([4d,2d], model.Items.Items.Select(x => x.Value));
        var child = model.Secondary.Value!;
        Assert.Same(model, child.Owner);
        edit.ApplyBatch([Op("""{"op":"setField","target":"$item","field":"alt","value":{"value":19}}""")]);
        Assert.Same(child, model.Secondary.Value);
        Assert.Equal(19, child.Value);
        Assert.Throws<ArgumentException>(() => edit.ApplyBatch([Op("""{"op":"setField","target":"$item","field":"alt","value":{"$type":"brush"}}""")]));
        Assert.Throws<ArgumentException>(() => edit.ApplyBatch([Op("""{"op":"setField","target":"$item","field":"primary","value":null}""")]));
        edit.ApplyBatch([Op("""{"op":"setField","target":"$item","field":"alt","value":null}"""),
            Op("""{"op":"setField","target":"$item","field":"items","value":[]}""")]);
        Assert.Null(child.Owner);
        Assert.Null(model.Secondary.Value);
        Assert.Empty(model.Items.Items);
    }

    [Fact]
    public void MountedDiagnosticsAreFilteredSanitizedAndClearedOnRepair() {
        var registry = Registry();
        var shader = new SkiaShaderElement { Name = "Lake", Preset = ShaderPreset.Custom, CustomSksl = "half4 main(float2 p) {\n  return unknownColor;\n}" };
        var media = new MediaElement { Name = "Player" };
        var widget = new GenOwnedElement();
        var document = TestRegistry.CreateDocument(registry, root => {
            root.Children.Add(shader);
            root.Children.Add(media);
            root.Children.Add(widget);
        });
        using var session = SceneSession.CreateIsolated(document, registry, ScenePurpose.Preview);
        using var surface = session.CreateSurface();
        media.SetMetadata(0, 0, 0, "private error detail");
        var all = SceneDiagnostics.Collect(surface);
        Assert.Contains(all, d => d.TargetId == widget.Id && d.Severity == "warning");
        Assert.DoesNotContain(all, d => d.Message.Contains("private error detail"));
        Assert.Equal("media", Assert.Single(SceneDiagnostics.Collect(surface, media.Id.ToString())).Source);
        var problem = Assert.Single(SceneDiagnostics.Collect(surface, "lake"));
        Assert.Equal("customSksl", problem.Field);
        Assert.Equal(shader.Id, problem.TargetId);
        Assert.Equal(2, problem.Line);
        Assert.Contains("unknownColor", problem.Message);
        shader.CustomSksl = "half4 main(float2 p) { return half4(1); }";
        media.SetMetadata(100, 100, 1, null);
        Assert.Empty(SceneDiagnostics.Collect(surface, "Lake"));
        Assert.Empty(SceneDiagnostics.Collect(surface, "Player"));
    }
}
