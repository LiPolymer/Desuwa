using System.Collections.Immutable;
using System.Text;

namespace Desuwa.Framework.Plugins;

/// <summary>Visual tone for a rendered template pill (domain-agnostic).</summary>
public enum TemplateTokenTone {
    Accent,
    Neutral,
    Critical
}

/// <summary>Additional literal offered by a template consumer, e.g. a clock format or metric token.</summary>
public sealed record TemplateSuggestion(
    string Label,
    string Text,
    Func<string>? Preview = null,
    string? Category = null);

/// <summary>Consumer-defined dynamic token recognized inside a template string (e.g. <c>{date:MM.dd}</c>).</summary>
public readonly record struct TemplateToken(
    int Start,
    int Length,
    string Label,
    string? Detail = null,
    TemplateTokenTone Tone = TemplateTokenTone.Neutral,
    int EditableStart = -1,
    int EditableLength = 0,
    string? Description = null) {
    public int End => Start + Length;
    public bool IsEditable =>
        EditableStart >= Start && EditableLength >= 0 && EditableStart + EditableLength <= End;
}

/// <summary>Recognizes consumer-specific dynamic tokens in a template string for pill rendering.</summary>
public delegate IEnumerable<TemplateToken> TemplateTokenParser(string source);

/// <summary>Reusable, composable token dialect (completions + pill parser) for template text fields.</summary>
public sealed record TemplateDialect(
    ImmutableArray<TemplateSuggestion> Suggestions,
    TemplateTokenParser? ParseTokens = null,
    string? Category = null);

/// <summary>Stable variable references embedded in an otherwise ordinary string. Offsets are UTF-16.</summary>
public static class TemplateText {
    internal const int Length = 42;
    internal readonly record struct Reference(int Start, Guid Id);
    public static string Token(Guid id) => $"{{var:{id:D}}}";

    internal static Reference[] Parse(string source) {
        List<Reference>? found = null;
        int offset = 0;
        while (offset <= source.Length - Length) {
            int start = source.IndexOf("{var:", offset, StringComparison.Ordinal);
            if (start < 0 || start + Length > source.Length) break;
            offset = start + 5;
            if (source[start + Length - 1] != '}' || !Guid.TryParseExact(source.AsSpan(offset, 36), "D", out var id) || id == Guid.Empty) continue;
            (found ??= []).Add(new(start, id));
            offset = start + Length;
        }
        return found?.ToArray() ?? [];
    }

    internal static readonly ReferenceAdapter<string> References = new(
        (source, visit) => {
            foreach (var item in Parse(source)) visit(new(ReferenceKind.Variable, item.Id));
        },
        (source, remap) => {
            StringBuilder? result = null;
            int offset = 0;
            foreach (var item in Parse(source)) {
                if (remap(item.Id) is not { } next || next == item.Id) continue;
                (result ??= new(source.Length)).Append(source, offset, item.Start - offset).Append(Token(next));
                offset = item.Start + Length;
            }
            return result?.Append(source, offset, source.Length - offset).ToString() ?? source;
        });
}
