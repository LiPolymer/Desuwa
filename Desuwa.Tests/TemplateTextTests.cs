using Desuwa.CorePlugin.Elements.Typography;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

[Collection(nameof(ModifierVariableRuntimeTests))]
public sealed class TemplateTextTests {
    [Fact]
    public void TypographyDynamicTokens_ParseWithExpectedLabelsDetailsAndEditability() {
        var registry = TestRegistry.CreateCore();
        var textField = TestRegistry.FindField<string>(registry, typeof(TypographyElement), "text");
        var hints = textField.Hints.Text;
        Assert.NotNull(hints);
        Assert.True(hints!.IsTemplate);
        var dialect = Assert.Single(hints.Dialects);
        Assert.NotNull(dialect.ParseTokens);

        var source = "{greeting} {date:MM.dd} {time:HH:mm:ss} {weekday} {unknown}";
        var tokens = dialect.ParseTokens!(source).ToArray();

        Assert.Equal(4, tokens.Length);
        Assert.Equal(("问候", (string?)null, false), (tokens[0].Label, tokens[0].Detail, tokens[0].IsEditable));
        Assert.Equal(("日期", "MM.dd", true), (tokens[1].Label, tokens[1].Detail, tokens[1].IsEditable));
        Assert.Equal("MM.dd", source.Substring(tokens[1].EditableStart, tokens[1].EditableLength));
        Assert.Equal(("时间", "HH:mm:ss", true), (tokens[2].Label, tokens[2].Detail, tokens[2].IsEditable));
        Assert.Equal("HH:mm:ss", source.Substring(tokens[2].EditableStart, tokens[2].EditableLength));
        Assert.Equal(("星期", (string?)null, false), (tokens[3].Label, tokens[3].Detail, tokens[3].IsEditable));

        // All Typography suggestions should provide live preview values rather than raw {brace} literals.
        Assert.NotEmpty(dialect.Suggestions);
        foreach (var suggestion in dialect.Suggestions) {
            Assert.NotNull(suggestion.Preview);
            var preview = suggestion.Preview!();
            Assert.False(string.IsNullOrWhiteSpace(preview));
            Assert.DoesNotContain('{', preview);
        }
    }

    [Fact]
    public void TemplateTextBox_EditableTokenCanBeUnpackedEditedRefoldedAndReeditedRepeatedly() {
        var registry = TestRegistry.CreateCore();
        var hints = TestRegistry.FindField<string>(registry, typeof(TypographyElement), "text").Hints.Text!;
        var box = new TemplateTextBox {
            Dialects = hints.Dialects,
            Text = "Prefix {date:MM.dd} suffix"
        };

        // Move caret away from the token (reproduces the prior bug where CaretIndex=0 immediately refolded on unpack).
        box.CaretIndex = 0;

        // 1st edit cycle
        Assert.True(box.TryBeginEditTokenAt(10));
        Assert.True(box.IsEditingToken);
        Assert.Equal("MM.dd", box.SelectedText);
        box.SelectedText = "yyyy-MM-dd";
        Assert.True(box.IsEditingToken);
        Assert.Equal("Prefix {date:yyyy-MM-dd} suffix", box.Text);
        box.EndEditToken(placeCaretAfter: true);
        Assert.False(box.IsEditingToken);

        // Move caret away again, then start a 2nd edit cycle on the updated token
        box.CaretIndex = 0;
        Assert.True(box.TryBeginEditTokenAt(10));
        Assert.True(box.IsEditingToken);
        Assert.Equal("yyyy-MM-dd", box.SelectedText);
        box.SelectedText = "dd/MM";
        Assert.Equal("Prefix {date:dd/MM} suffix", box.Text);

        // Moving caret outside the token span refolds it automatically
        box.CaretIndex = 0;
        Assert.False(box.IsEditingToken);

        // 3rd edit cycle still works cleanly
        Assert.True(box.TryBeginEditTokenAt(10));
        Assert.True(box.IsEditingToken);
        Assert.Equal("dd/MM", box.SelectedText);
    }

    [Fact]
    public void TemplateTextBox_SupportsCustomNonBraceDialect() {
        var customDialect = new TemplateDialect(
            [new("CPU", "$cpu(avg)")],
            source => {
                int idx = source.IndexOf("$cpu(", StringComparison.Ordinal);
                if (idx < 0) return [];
                int end = source.IndexOf(')', idx);
                if (end < 0) return [];
                return [new TemplateToken(idx, end - idx + 1, "CPU", source[(idx + 5)..end],
                    TemplateTokenTone.Neutral, EditableStart: idx + 5, EditableLength: end - idx - 5)];
            },
            Category: "系统监控");

        var box = new TemplateTextBox {
            Dialects = [customDialect],
            Text = "Load: $cpu(avg)"
        };

        box.CaretIndex = 0;
        Assert.True(box.TryBeginEditTokenAt(8));
        Assert.Equal("avg", box.SelectedText);
        box.SelectedText = "max";
        box.EndEditToken();
        Assert.Equal("Load: $cpu(max)", box.Text);
        Assert.True(box.TryBeginEditTokenAt(8));
        Assert.Equal("max", box.SelectedText);
    }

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
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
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
        using var session = SceneSession.CreateIsolated(doc, registry, ScenePurpose.Editor);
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
