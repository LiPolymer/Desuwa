using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class TemplateTextTests {
    [Fact]
    public void CloneRemapsEachReferenceButNotMalformedTextOrClockFormats() {
        var registry = TestRegistry.CreateCore();
        var variable = new SceneVariable();
        var token = TemplateText.Token(variable.Id);
        string tail = "{time:HH:mm}{var:broken}" + token[..^1];
        var text = new TypographyElement { Text = token + token + tail };
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(text));
        doc.Variables.Add(variable);
        Assert.Equal(2, doc.Variables.CountReferences(registry)[variable.Id]);
        var clone = new CloneContext(registry).CloneSubtreeWithVariables(doc, text);
        var next = TemplateText.Token(Assert.Single(clone.Variables).Id);
        Assert.NotEqual(token, next);
        Assert.Equal(next + next + tail, Assert.IsType<TypographyElement>(clone.Element).Text);
        Assert.Equal(token + token + tail, text.Text);
    }

    [Fact]
    public void LiteralValuesNeverReenterTemplateParsingAndMissingIdsRecover() {
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var variable = new SceneVariable { Kind = DriverValueKind.String };
        string token = TemplateText.Token(variable.Id);
        variable.Value = DriverValue.FromString(token + "{year}");
        doc.Variables.Add(variable);
        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        int updates = 0;
        using var template = new TemplateTextBinding(surface.Root, () => updates++);
        template.SetSource("{year}" + token);
        Assert.Equal("2026" + token + "{year}", template.Render(s => s.Replace("{year}", "2026")));
        variable.Name = "renamed";
        Assert.Equal(0, updates);
        doc.Variables.Remove(variable);
        Assert.Equal("{year}[缺失变量]", template.Render());
        doc.Variables.Add(variable);
        Assert.Equal("{year}" + token + "{year}", template.Render());
        Assert.Equal(2, updates);
    }

    [Fact]
    public void DrivenStringSwitchesDemandAndReleasesPreviousSource() {
        var registry = TestRegistry.CreateCore();
        var a = new SceneVariable { Value = DriverValue.FromNumber(4) };
        var b = new SceneVariable { Value = DriverValue.FromNumber(8) };
        var source = new SceneVariable { Kind = DriverValueKind.String, Value = DriverValue.FromString(TemplateText.Token(a.Id)) };
        var text = new TypographyElement();
        text.Drivers.For("text").Operations = [new VariableDriver(source.Id)];
        var doc = TestRegistry.CreateDocument(registry, root => root.Children.Add(text));
        doc.Variables.Add(a);
        doc.Variables.Add(b);
        doc.Variables.Add(source);
        using var session = new SceneSession(doc, registry, ScenePurpose.Editor);
        using var surface = session.CreateSurface();
        var context = surface.Root.Find(text.Id)!;
        int updates = 0;
        using var binding = new TemplateTextBinding(context, () => updates++);
        context.BindDrivers(values => binding.SetSource(values.GetString("text", text.Text)));
        Assert.Equal("4", binding.Render());
        source.Value = DriverValue.FromString(TemplateText.Token(b.Id));
        Assert.Equal("8", binding.Render());
        a.Value = DriverValue.FromNumber(10);
        Assert.Equal(0, updates);
        b.Value = DriverValue.FromNumber(11);
        Assert.Equal("11", binding.Render());
        Assert.Equal(1, updates);
    }
}
