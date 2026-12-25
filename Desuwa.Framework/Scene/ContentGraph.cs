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
/// OwnedModels, Drivers, Variables) and reference graphs (ReferenceAdapter fields, FileSlot/AssetSlot bridges,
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
        HashSet<(FileSlotType Type, FileReference? File)>? seenFileRefs = null;

        // 1. ReferenceAdapter<T> fields declared via PropertyType<T>
        IReadOnlyList<ModelField> fields = model is Driver driver
            ? driver.GetFields()
            : entry?.GetFields() ?? [];
        for (int i = 0; i < fields.Count; i++) {
            var field = fields[i];
            if (!field.Type.HasReferences || !field.IsBound || field.Persist?.Invoke(model) == false) continue;
            field.CollectReferences(model, reference => {
                if (reference.Kind == ReferenceKind.File && reference.FileSlotType != null)
                    (seenFileRefs ??= []).Add((reference.FileSlotType, reference.File));
                visit(new ContentReferenceHit(model, entry, node.OwningElement,
                    reference.SlotName ?? field.Label, reference, field));
            });
        }

        // 2. Legacy FileSlot / AssetSlot bindings (deduplicated against Properties.File fields)
        if (entry?.References is { } slots) {
            foreach (var slot in slots) {
                if (slot is FileSlotBinding fileSlot) {
                    var value = fileSlot.Get(model);
                    if (value == null) continue;
                    if (seenFileRefs?.Contains((fileSlot.Type, value)) == true) continue;
                    visit(new ContentReferenceHit(model, entry, node.OwningElement, fileSlot.Type.Name,
                        new ContentReference(
                            ReferenceKind.File,
                            AssetId: value is FileReference.Managed managed ? managed.AssetId : null,
                            File: value,
                            FileSlotType: fileSlot.Type,
                            SlotName: fileSlot.Type.Name)));
                } else if (slot is AssetSlotBinding assetSlot && assetSlot.Get(model) is { } assetId) {
                    visit(new ContentReferenceHit(model, entry, node.OwningElement, assetSlot.Name,
                        new ContentReference(ReferenceKind.Asset, TargetId: assetId.Value, AssetId: assetId, SlotName: assetSlot.Name)));
                }
            }
        }

        // 3. Domain reference edges: VariableDriver & PrefabElement
        if (model is VariableDriver { VariableId: { } varId } && varId != Guid.Empty) {
            visit(new ContentReferenceHit(model, entry, node.OwningElement, "variable",
                new ContentReference(ReferenceKind.Variable, TargetId: varId)));
        } else if (model is PrefabElement prefab) {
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
