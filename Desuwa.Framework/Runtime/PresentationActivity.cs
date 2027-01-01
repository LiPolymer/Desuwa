using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Runtime;

/// <summary>
/// Describes what can change the presentation without an edit, not whether a view is safe to preview.
/// Elements, modifiers, and arrangements report instance-dynamic <c>Activity</c> because their needs can depend
/// on current model state; driver registrations declare static <see cref="DriverRegistration.Activity"/> once at registration.
/// </summary>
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
        var vars = document.Variables.Count == 0 && document.Board.Nodes.IsEmpty ? null :
            document.Variables.Concat(document.Board.Outputs).ToDictionary(static v => v.Id);
        return Get(document.Root, registry, vars);
    }

    static PresentationActivity Get(Element root, PluginRegistry? registry, Dictionary<Guid, SceneVariable>? vars) {
        if (!root.IsEnabled)
            return PresentationActivity.Static;

        var activity = root.Activity | DriversActivity(root, registry, vars);
        var modifiers = root.Modifiers;
        for (var i = 0; i < modifiers.Count; i++) {
            var modifier = modifiers[i];
            if (modifier.IsEnabled)
                activity |= modifier.Activity | DriversActivity(modifier, registry, vars);
        }
        if (root is IContainer container) {
            activity |= container.Arrangement.Activity | DriversActivity(container.Arrangement, registry, vars);
            Dictionary<Guid, Arrangements.Placement>? placements = null;
            container.Children.Placements.TryGetValue(container.Arrangement, out placements);
            var children = container.Children;
            for (var i = 0; i < children.Count; i++) {
                var child = children[i];
                if (!child.IsEnabled)
                    continue;
                if (placements != null && placements.TryGetValue(child.Id, out var placement))
                    activity |= placement.Activity | DriversActivity(placement, registry, vars, placementOwner: container.Arrangement);
                activity |= Get(child, registry, vars);
            }
        }
        return activity;
    }

    static PresentationActivity DriversActivity(
        ModelNode model,
        PluginRegistry? registry,
        Dictionary<Guid, SceneVariable>? vars,
        HashSet<Guid>? visited = null,
        Arrangements.Arrangement? placementOwner = null) {
        var activity = model is OwnedModel owned ? owned.Activity : PresentationActivity.Static;
        foreach (var child in model.OwnedChildren)
            activity |= DriversActivity(child, registry, vars, visited);
        if (model.Drivers.Count == 0)
            return activity;
        var registration = placementOwner != null ? registry?[placementOwner].Placement
            : model is SceneVariable ? null : registry?[model.GetType()];
        var slots = registration?.GetDriverSlotMap();
        foreach (var (key, stack) in model.Drivers) {
            if (slots?.GetValueOrDefault(key)?.Active?.Invoke(model) == false) continue;
            foreach (var driver in DriverTree.Walk(stack.Operations, enabledOnly: true, registry)) {
                foreach (var child in driver.OwnedChildren)
                    activity |= DriversActivity(child, registry, vars, visited);
                if (driver.SourceId == DriverSources.Variable) {
                    if (vars != null && driver.VariableId is { } id && vars.TryGetValue(id, out var variable)) {
                        visited ??= [];
                        if (visited.Add(id))
                            activity |= DriversActivity(variable, registry, vars, visited);
                    }
                } else if (registry?.FindDriver(driver.SourceId) is { } driverReg) {
                    activity |= driverReg.Activity;
                } else {
                    activity |= PresentationActivity.Animated | PresentationActivity.Pointer;
                }
            }
        }
        return activity;
    }
}
