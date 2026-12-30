using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

/// <summary>A current issue with optional serialized field id and one-based source coordinates.</summary>
public sealed record RuntimeDiagnostic(string Severity, string Message, string Source,
    string? Field = null, int? Line = null, int? Column = null);

/// <summary>
/// Implement on an element, its view, an arrangement, a modifier or its runtime.
/// Called synchronously on the UI thread. Read existing state without changing the scene,
/// starting work or exposing private paths, credentials or source text.
/// </summary>
public interface IRuntimeDiagnosticProvider {
    IEnumerable<RuntimeDiagnostic> GetDiagnostics();
}

public sealed record SceneDiagnostic(Guid TargetId, string Type, string Severity, string Message, string Source,
    string? Field = null, int? Line = null, int? Column = null, IReadOnlyList<Guid>? InstancePath = null);

public static class SceneDiagnostics {
    /// <summary>Collect mounted diagnostics by id or element name. An element includes its attached
    /// arrangement and modifiers. Selecting a prefab instance includes its nested scene.</summary>
    public static IReadOnlyList<SceneDiagnostic> Collect(SceneSurface surface, string? target = null) {
        var result = new List<SceneDiagnostic>();
        Guid? filter = Guid.TryParse(target, out var id) ? id : null;
        Visit(surface, string.IsNullOrWhiteSpace(target), null);
        return result;

        void Visit(SceneSurface current, bool all, Guid[]? path) {
            var registry = current.Registry;
            foreach (var host in current.Hosts) {
                if (host.View is not { } view) continue;
                var element = host.Context.Element;
                bool selected = all || element.Id == filter ||
                    (filter == null && string.Equals(element.Name, target, StringComparison.OrdinalIgnoreCase));
                if (selected) {
                    var type = registry[element].Id;
                    Read(element, element.Id, type, path);
                    Read(view, element.Id, type, path);
                    if (view is PrefabElementView { SubSurface: null })
                        result.Add(new(element.Id, type, "error", "无法加载组件预置。", "prefab", InstancePath: path));
                }
                if (view is PrefabElementView { SubSurface: { } nested })
                    Visit(nested, selected, [.. path ?? [], element.Id]);
                if (element is IContainer { Arrangement: { } arrangement } && (selected || arrangement.Id == filter))
                    Read(arrangement, arrangement.Id, registry[arrangement].Id, path);
                foreach (var modifier in host.Chain.TrackedModifiers) {
                    if (!selected && modifier.Id != filter) continue;
                    var type = registry[modifier].Id;
                    Read(modifier, modifier.Id, type, path);
                    Read(host.GetRuntime(modifier), modifier.Id, type, path);
                }
                foreach (var link in host.Chain.UnresolvedPrefabs)
                    if (selected || link.Id == filter)
                        result.Add(new(link.Id, registry[link].Id, "error", "无法加载修饰器预置。", "prefab", InstancePath: path));
            }
        }

        void Read(object? subject, Guid targetId, string type, Guid[]? path) {
            if (subject is IMissingModel missing)
                result.Add(new(targetId, missing.OriginalType, "error", "缺少提供此类型的插件。", "plugin", InstancePath: path));
            if (subject is not IRuntimeDiagnosticProvider provider) return;
            try {
                foreach (var issue in provider.GetDiagnostics())
                    result.Add(new(targetId, type, issue.Severity, issue.Message, issue.Source,
                        issue.Field, issue.Line, issue.Column, path));
            } catch (Exception) {
                // A plugin failure must not hide unrelated issues or expose exception details.
                result.Add(new(targetId, type, "warning", "插件无法提供诊断信息。", "plugin", InstancePath: path));
            }
        }
    }
}
