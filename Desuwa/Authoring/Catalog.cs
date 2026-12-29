using System;
using System.Linq;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal static class Catalog {
    static string? Label(ModelRegistration registration) => registration switch {
        ElementRegistration e => e.Catalog?.Name,
        ModifierRegistration m => m.Catalog?.Name,
        DriverRegistration d => d.Label,
        ArrangementRegistration a => a.ArrangementName,
        _ => registration.InspectorTitle
    };

    internal static object Search(PluginRegistry registry, string query) => new {
        models = registry.Registrations.Select(r => new {
            r.Id, r.PluginId, kind = r.GetType().Name.Replace("Registration", ""), label = Label(r)
        }).Where(x => $"{x.Id} {x.kind} {x.label} {x.PluginId}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(),
        prefabs = registry.Prefabs.Where(p => p.Info.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(p => new { p.Info.Id, p.Info.Name, kind = p.Info.Kind.ToString() }).ToArray()
    };

    static object[] Fields(ModelRegistration registration) => registration.GetFields().Where(f => !f.Transient)
        .Select(f => (object)new {
            f.Id, f.Label, type = f.Type.ValueType.Name, initial = f.Type.EncodeBoxed(f.DefaultObject),
            f.Drivable, f.Exposable, signal = f.SignalKind?.ToString(), f.Hints.Number, f.Choices
        }).ToArray();

    internal static object Describe(ModelRegistration entry) => new {
        entry.Id, label = Label(entry), fields = Fields(entry), owned = AuthoringPlugins.OwnedKeys(entry),
        placement = entry is ArrangementRegistration { Placement: { } p } ? Fields(p) : null,
        slots = entry.GetDriverSlots().Select(s => new { s.Id, kind = s.Kind.ToString(), s.Unit }),
        driver = entry is DriverRegistration d ? new {
            input = d.Input.Kind?.ToString(), d.Input.ReadsInput, output = d.OutputKind.ToString(),
            stacks = d.Stacks.Select(s => new { s.Id, input = s.InputKind.ToString(), output = s.OutputKind.ToString() })
        } : null
    };
}
