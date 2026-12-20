using System.Collections.Immutable;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

// Describes what can change the presentation without an edit, not whether a view is safe to preview.
[Flags]
public enum PresentationActivity {
    Static = 0,
    OnChange = 1,
    Animated = 2,
    Pointer = 4
}

public static class SceneActivity {
    public static PresentationActivity Get(Element root) => Get(root, null, null);

    public static PresentationActivity Get(SceneDocument document, PluginRegistry registry) {
        var vars = document.Variables.Count == 0 ? null : document.Variables.ToDictionary(static v => v.Id);
        return Get(document.Root, registry, vars);
    }

    static PresentationActivity Get(Element root, PluginRegistry? registry, Dictionary<Guid, SceneVariable>? vars) {
        if (!root.IsEnabled)
            return PresentationActivity.Static;

        var activity = root.Activity | DriversActivity(root.Drivers, registry, vars);
        var modifiers = root.Modifiers;
        for (var i = 0; i < modifiers.Count; i++) {
            var modifier = modifiers[i];
            if (modifier.IsEnabled)
                activity |= modifier.Activity | DriversActivity(modifier.Drivers, registry, vars);
        }
        if (root is IContainer container) {
            activity |= container.Arrangement.Activity | DriversActivity(container.Arrangement.Drivers, registry, vars);
            Dictionary<Guid, Arrangements.Placement>? placements = null;
            container.Children.Placements.TryGetValue(container.Arrangement, out placements);
            var children = container.Children;
            for (var i = 0; i < children.Count; i++) {
                var child = children[i];
                if (!child.IsEnabled)
                    continue;
                if (placements != null && placements.TryGetValue(child.Id, out var placement))
                    activity |= placement.Activity | DriversActivity(placement.Drivers, registry, vars);
                activity |= Get(child, registry, vars);
            }
        }
        return activity;
    }

    static PresentationActivity DriversActivity(
        ImmutableList<ValueDriver> drivers,
        PluginRegistry? registry,
        Dictionary<Guid, SceneVariable>? vars,
        HashSet<Guid>? visited = null) {
        if (drivers.Count == 0)
            return PresentationActivity.Static;
        var activity = PresentationActivity.Static;
        for (int i = 0; i < drivers.Count; i++) {
            var driver = drivers[i];
            if (!driver.Enabled)
                continue;
            if (driver.SourceId == DriverSources.Variable) {
                if (vars != null && driver.VariableId is { } id && vars.TryGetValue(id, out var variable)) {
                    visited ??= [];
                    if (visited.Add(id))
                        activity |= DriversActivity(variable.Drivers, registry, vars, visited);
                }
            } else if (registry?.FindDriverSource(driver.SourceId) is { } desc) {
                activity |= desc.Activity;
            } else if (driver.SourceId is DriverSources.Wave or DriverSources.Spin) {
                activity |= PresentationActivity.Animated;
            } else if (driver.SourceId is DriverSources.Hover or DriverSources.PointerX or DriverSources.PointerY) {
                activity |= PresentationActivity.Pointer;
            }
        }
        return activity;
    }
}
