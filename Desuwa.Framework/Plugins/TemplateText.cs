using System.Text;

namespace Desuwa.Framework.Plugins;

/// <summary>Additional literal offered by a template consumer, e.g. a clock format.</summary>
public sealed record TemplateSuggestion(string Label, string Text);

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
