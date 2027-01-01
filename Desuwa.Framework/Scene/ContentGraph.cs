using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Scene;

public readonly record struct ContentNodeVisit(
    ModelNode Model,
    ModelRegistration? Registration,
    Element? OwningElement,
    ModelNode? Parent);

public readonly record struct ContentReferenceHit(
    ModelNode Owner,
    ModelRegistration? Registration,
    Element? OwningElement,
    string SlotName,
    ContentReference Reference,
    ModelField? Field = null);

/// <summary>
/// Unified schema traversal over ownership trees (Elements, Modifiers, Arrangements, Placements,
/// OwnedModels, Drivers, Variables) and reference graphs (ReferenceAdapter fields,
/// VariableDriver, PrefabElement). Pure content model (no UI dependencies).
/// </summary>
public static class ContentGraph {
    public static void Walk(SceneDocument document, PluginRegistry registry, Action<ContentNodeVisit> visit) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(visit);

        WalkElement(document.Root, null, registry, visit);
        foreach (var variable in document.Variables)
            WalkNode(variable, null, null, null, registry, visit);
        foreach (var block in document.Board.Detached) {
            WalkSubtree(block.Model, registry, visit);
            foreach (var saved in block.Placements) {
                var layout = registry.Find(saved.LayoutType) as ArrangementRegistration;
                WalkNode(saved.Value, layout?.Placement, block.Model as Element, null, registry, visit);
            }
        }
        foreach (var node in document.Board.Nodes)
            foreach (var output in node.Outputs)
                WalkNode(output, null, null, null, registry, visit);
    }

    public static void WalkSubtree(ModelNode root, PluginRegistry registry, Action<ContentNodeVisit> visit,
        Element? owningElement = null) {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(visit);

        if (root is Element element)
            WalkElement(element, element.Parent as ModelNode, registry, visit);
        else
            WalkNode(root, ResolveRegistration(root, registry), owningElement, root.ParentNode, registry, visit);
    }

    static void WalkElement(Element element, ModelNode? parent, PluginRegistry registry, Action<ContentNodeVisit> visit) {
        WalkNode(element, registry[element], element, parent, registry, visit);
        foreach (var modifier in element.Modifiers)
            WalkNode(modifier, registry[modifier], element, element, registry, visit);
        if (element is not IContainer container)
            return;

        var activeLayout = container.Arrangement;
        WalkNode(activeLayout, registry[activeLayout], element, element, registry, visit);
        foreach (var (layout, placements) in container.Children.Placements) {
            var layoutReg = registry[layout];
            if (layout != activeLayout)
                WalkNode(layout, layoutReg, element, element, registry, visit);
            foreach (var child in container.Children) {
                if (placements.TryGetValue(child.Id, out var placement))
                    WalkNode(placement, layoutReg.Placement, child, layout, registry, visit);
            }
        }
        foreach (var child in container.Children)
            WalkElement(child, element, registry, visit);
    }

    static void WalkNode(ModelNode model, ModelRegistration? registration, Element? owningElement, ModelNode? parent,
        PluginRegistry registry, Action<ContentNodeVisit> visit) {
        visit(new ContentNodeVisit(model, registration, owningElement, parent));

        foreach (var child in model.OwnedChildren)
            WalkNode(child, registry[child.GetType()], owningElement, model, registry, visit);

        var stacks = model is Driver operation ? operation.Stacks : model.Drivers;
        foreach (var (_, stack) in stacks)
            foreach (var driver in stack.Operations)
                WalkNode(driver, registry.FindDriver(driver.SourceId), owningElement,
                    stack.Owner?.Model ?? model, registry, visit);
    }

    internal static ModelRegistration? ResolveRegistration(ModelNode model, PluginRegistry registry) => model switch {
        SceneVariable => null,
        Driver driver => registry.Find(driver.SourceId),
        Placement => registry.Registrations.OfType<ArrangementRegistration>()
            .Select(r => r.Placement).FirstOrDefault(p => p?.ModelType == model.GetType()),
        _ => registry[model.GetType()]
    };

    public static void VisitReferences(SceneDocument document, PluginRegistry registry, Action<ContentReferenceHit> visit) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(visit);

        Walk(document, registry, node => VisitNodeReferences(node, registry, visit));
    }

    public static void VisitReferences(ModelNode root, PluginRegistry registry, Action<ContentReferenceHit> visit,
        Element? owningElement = null) {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(visit);

        WalkSubtree(root, registry, node => VisitNodeReferences(node, registry, visit), owningElement);
    }

    static void VisitNodeReferences(ContentNodeVisit node, PluginRegistry registry, Action<ContentReferenceHit> visit) {
        var model = node.Model;
        var entry = node.Registration;

        // 1. ReferenceAdapter<T> fields declared via PropertyType<T>
        IReadOnlyList<ModelField> fields = model is Driver driver
            ? driver.GetFields()
            : entry?.GetFields() ?? [];
        for (int i = 0; i < fields.Count; i++) {
            var field = fields[i];
            if (!field.Type.HasReferences || !field.IsBound || field.Persist?.Invoke(model) == false) continue;
            field.CollectReferences(model, reference => {
                visit(new ContentReferenceHit(model, entry, node.OwningElement,
                    reference.SlotName ?? field.Label, reference, field));
            });
        }

        // 2. Domain reference edges: VariableDriver & PrefabElement
        if (model is SceneVariable variable && variable.Value.Constraint != null)
            SnapshotReferences.VisitResource(variable.Value, registry, reference =>
                visit(new(model, entry, node.OwningElement, variable.Name, reference)));
        if (model is VariableDriver { VariableId: { } varId } source && varId != Guid.Empty) {
            bool port = source.PortKind != null;
            visit(new ContentReferenceHit(model, entry, node.OwningElement, port ? "output" : "variable",
                new ContentReference(port ? ReferenceKind.Port : ReferenceKind.Variable, TargetId: varId)));
        } else if (model is IPrefabInstance prefab) {
            if (prefab.PrefabId != Guid.Empty)
                visit(new ContentReferenceHit(model, entry, node.OwningElement, "prefab",
                    new ContentReference(ReferenceKind.Prefab, TargetId: prefab.PrefabId)));
            SnapshotReferences.Visit(prefab, registry, reference =>
                visit(new(model, entry, node.OwningElement, reference.SlotName ?? "overrides", reference)));
        }
    }

    public static HashSet<Guid> CollectVariableIds(ModelNode root, PluginRegistry registry) {
        var ids = new HashSet<Guid>();
        VisitReferences(root, registry, hit => {
            if (hit.Reference.Kind == ReferenceKind.Variable && hit.Reference.TargetId is { } id && id != Guid.Empty)
                ids.Add(id);
        });
        return ids;
    }

    internal static SceneVariable[] VariableClosure(IReadOnlyList<ModelNode> roots, SceneDocument source, PluginRegistry registry) {
        if (source.Variables.Count == 0) return [];
        var needed = new HashSet<Guid>();
        var pending = new Queue<Guid>();
        void Collect(ContentReferenceHit hit) {
            if (hit.Reference.Kind == ReferenceKind.Variable && hit.Reference.TargetId is { } id && needed.Add(id))
                pending.Enqueue(id);
        }
        foreach (var root in roots) VisitReferences(root, registry, Collect);
        if (pending.Count == 0) return [];
        var byId = source.Variables.ToDictionary(v => v.Id);
        while (pending.TryDequeue(out var id))
            if (byId.TryGetValue(id, out var variable)) VisitReferences(variable, registry, Collect);
        return source.Variables.Where(v => needed.Contains(v.Id)).ToArray();
    }

    public static HashSet<Guid> CollectPrefabIds(ModelNode root, PluginRegistry registry) {
        var ids = new HashSet<Guid>();
        VisitReferences(root, registry, hit => {
            if (hit.Reference.Kind == ReferenceKind.Prefab && hit.Reference.TargetId is { } id && id != Guid.Empty)
                ids.Add(id);
        });
        return ids;
    }

    public static HashSet<AssetId> CollectAssetIds(SceneDocument document, PluginRegistry registry) {
        var ids = new HashSet<AssetId>();
        VisitReferences(document, registry, hit => {
            if (hit.Reference.AssetId is { } id && id.Value != Guid.Empty)
                ids.Add(id);
        });
        return ids;
    }
}
