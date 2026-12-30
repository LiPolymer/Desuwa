using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal static class Catalog {
    internal const string DescribeHelp = "Describe one type (type) or up to 32 IDs (types). Core IDs accept short names. detail: compact (batch default) or full (single default); includes usage, choices, child models and placement.";

    static string? Label(ModelRegistration registration) => registration switch {
        ElementRegistration e => e.Catalog?.Name,
        ModifierRegistration m => m.Catalog?.Name,
        DriverRegistration d => d.Label,
        ArrangementRegistration a => a.ArrangementName,
        OwnedRegistration o => o.Label,
        _ => registration.InspectorTitle
    };

    internal static object Search(PluginRegistry registry, string query) => new {
        models = registry.Registrations.Select(r => new {
            r.Id, r.PluginId, kind = r.GetType().Name.Replace("Registration", ""), label = Label(r)
        }).Where(x => $"{x.Id} {x.kind} {x.label} {x.PluginId}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(),
        prefabs = registry.Prefabs.Where(p => p.Info.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(p => new { p.Info.Id, p.Info.Name, kind = p.Info.Kind.ToString() }).ToArray()
    };

    internal static ModelRegistration Lookup(PluginRegistry registry, string id) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return registry.Find(id.Contains(':') ? id : "desuwa.core:" + id)
            ?? throw new ArgumentException($"Unknown model '{id}'. Use catalog_search for registered IDs.");
    }

    internal static object Describe(PluginRegistry registry, string? type, string[]? types, string? detail) {
        if ((type == null) == (types == null) || types is { Length: < 1 or > 32 })
            throw new ArgumentException("Provide type or 1–32 types, not both.");
        var entries = (types ?? [type!]).Select(id => Lookup(registry, id)).Distinct().ToArray();
        detail ??= types == null ? "full" : "compact";
        return detail switch {
            "compact" => string.Join("\n", entries.Select(entry => Compact(registry, entry))),
            "full" when types == null => Full(registry, entries[0]),
            "full" => entries.Select(entry => Full(registry, entry)).ToArray(),
            _ => throw new ArgumentException("detail must be 'compact' or 'full'.")
        };
    }

    // Optional codecs store the editing hints on their inner type.
    internal static PropertyType Inner(ModelField field) => field.Hints.InnerType ?? field.Type;
    internal static ImmutableArray<FieldChoice> Choices(ModelField field) => Inner(field).Hints.Choice?.Choices ?? [];

    internal static string EncodedType(ModelField field) {
        if (Choices(field) is { Length: > 0 } choices)
            return string.Join(" | ", choices.Select(c => JsonSerializer.Serialize(c.Id)));
        var inner = Inner(field);
        if (inner.ValueType == typeof(string)) return "string";
        if (inner.ValueType == typeof(bool)) return "boolean";
        if (inner.Hints.Number != null && inner.ValueType.IsPrimitive) return "number";
        return field.Type.EncodeBoxed(field.DefaultObject)?.GetValueKind() switch {
            JsonValueKind.String => "string", JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean", JsonValueKind.Array => "unknown[]", _ => "unknown"
        };
    }

    static object[] Fields(ModelRegistration registration) => registration.GetFields().Where(f => !f.Transient)
        .Select(f => (object)new {
            f.Id, f.Label, type = Inner(f).ValueType.Name, initial = f.Type.EncodeBoxed(f.DefaultObject),
            optional = f.Hints.IsOptional, writable = f.IsWritable, conditional = f.Persist != null,
            f.Drivable, f.Exposable, signal = f.SignalKind?.ToString(), Inner(f).Hints.Number, choices = Choices(f)
        }).ToArray();

    static object Full(PluginRegistry registry, ModelRegistration entry) => new {
        entry.Id, label = Label(entry), help = entry.AuthoringHelp, fields = Fields(entry),
        owned = entry.Children.Select(c => c.Key).ToArray(),
        children = entry.Children.Select(c => new { c.Key, kind = c.Kind.ToString(),
            types = AuthoringPlugins.ChildTypes(registry, c).Select(t => t.Id).ToArray() }).ToArray(),
        placement = entry is ArrangementRegistration { Placement: { } p } ? Fields(p) : null,
        slots = entry.GetDriverSlots().Select(s => new { s.Id, kind = s.Kind.ToString(), s.Unit }).ToArray(),
        driver = entry is DriverRegistration d ? new {
            input = d.Input.Kind?.ToString(), d.Input.ReadsInput, output = d.OutputKind.ToString(), d.TransparentStack,
            stacks = d.Stacks.Select(s => new { s.Id, input = s.InputKind.ToString(), output = s.OutputKind.ToString() }).ToArray()
        } : null
    };

    static string Compact(PluginRegistry registry, ModelRegistration entry) {
        var text = new StringBuilder(entry.Id);
        if (entry is DriverRegistration d) {
            text.Append(" (").Append(d.Input.ReadsInput ? d.Input.Kind?.ToString() ?? "any" : "source")
                .Append(" -> ").Append(d.TransparentStack == null ? d.OutputKind.ToString() : "via " + d.TransparentStack).Append(')');
            foreach (var s in d.Stacks) text.Append(' ').Append(s.Id).Append(':').Append(s.InputKind).Append("->").Append(s.OutputKind);
        }
        WriteFields(entry);
        if (entry is ArrangementRegistration { Placement: { } p }) {
            text.Append(" place");
            WriteFields(p);
        }
        if (entry.AuthoringHelp != null) text.AppendLine().Append(entry.AuthoringHelp);
        return text.ToString();

        void WriteFields(ModelRegistration model) {
            text.Append(" {");
            foreach (var f in model.GetFields()) {
                if (f.Transient) continue;
                var type = EncodedType(f);
                text.Append(' ').Append(f.Id).Append(f.Hints.IsOptional ? "?:" : ":")
                    .Append(type == "unknown" ? Inner(f).ValueType.Name : type)
                    .Append('=').Append(f.Type.EncodeBoxed(f.DefaultObject)?.ToJsonString() ?? "null");
                if (Inner(f).Hints.Number is { } number)
                    text.Append(FormattableString.Invariant($" [{number.Min}..{number.Max}]"));
                if (f.Drivable) text.Append(" drive");
                if (!f.IsWritable) text.Append(" readonly");
                text.Append(';');
            }
            foreach (var c in model.Children) {
                text.Append(' ').Append(c.Key).Append(':').AppendJoin('|', AuthoringPlugins.ChildTypes(registry, c).Select(t => t.Id));
                text.Append(c.Kind switch { ChildKind.List => "[]", ChildKind.Slot => "?", _ => "" }).Append(';');
            }
            text.Append(" }");
        }
    }
}
