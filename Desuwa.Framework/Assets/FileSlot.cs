using Avalonia.Media.Imaging;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Assets;

public sealed record FileAssetKind(string Id, FileSlotType Type,
    Func<string, CancellationToken, Task<Bitmap>> ThumbnailAsync, Func<FileReference, Element>? CreateElement,
    bool IsPlayable = false, Func<string, IAssetPreview>? CreatePreview = null);

public sealed record FileSceneFactory(FileSlotType Type, Func<FileReference, string, SceneDocument> Create);

public sealed record CollectionSceneFactory(ResourceConstraint Constraint, Func<ResourceCollection, string, SceneDocument> Create);

public readonly record struct AssetDependency(AssetId Id, Guid ElementId, string ElementName, string SlotName);

// A live slot is only for the duration of a visit. Cache its immutable value, not the model.
public readonly struct FileSlot {
    readonly object _model;
    readonly Func<FileReference?>? _read;
    readonly Action<FileReference?>? _write;
    readonly Action<ResourceCollection.Snapshot>? _freeze;
    readonly ModelField? _field;
    readonly FileSlotType _type;

    internal FileSlot(Element owner, FileSlotType type, Func<FileReference?> read, Action<FileReference?> write, ModelRegistration entry,
        Action<ResourceCollection.Snapshot>? freeze = null) {
        ElementId = owner.Id;
        ElementName = owner.Name;
        _model = owner;
        _read = read;
        _write = write;
        _freeze = freeze;
        _field = null;
        _type = type;
        Registration = entry;
    }

    internal FileSlot(Element owner, IDrivable model, ModelField field, FileSlotType type, ModelRegistration entry) {
        ElementId = owner.Id;
        ElementName = owner.Name;
        _model = model;
        _read = null;
        _write = null;
        _field = field;
        _type = type;
        Registration = entry;
    }

    public ModelRegistration Registration { get; }
    public Guid ElementId { get; }
    public string ElementName { get; }
    public FileSlotType Type => _type;
    public FileReference? Value => _read != null
        ? _read()
        : _field!.ReadObject((IDrivable)_model) as FileReference;

    public void Freeze(ResourceCollection.Snapshot snapshot) =>
        (_freeze ?? throw new InvalidOperationException("Not a folder collection."))(snapshot);

    public void Set(FileReference? value) {
        if (_write != null)
            _write(value);
        else
            _field!.WriteObject((IDrivable)_model, value);
    }
}

public static class SceneFiles {
    // Follow the same unified ownership tree as ContentGraph, visiting Properties.File/Asset fields
    // and inline override snapshot references.
    public static void VisitFiles(this PluginRegistry registry, SceneDocument document, Action<FileSlot> visit) =>
        VisitReferences(registry, document, visit, null);

    public static void VisitReferences(this PluginRegistry registry, SceneDocument document, Action<FileSlot> file,
        Action<AssetDependency>? asset) {
        ContentGraph.Walk(document, registry, node => {
            var model = node.Model;
            var entry = node.Registration;
            if (model is SceneVariable variable && variable.Value.Constraint is { } type) {
                if (type.CollectionMember is { } member && variable.Value.AsResource() is ResourceCollection)
                    ResourceCollection.VisitFiles(member, () => variable.Value.AsResource() as ResourceCollection,
                        next => variable.Value = DriverValue.FromResource(type, next),
                        (fileType, read, write, freeze) => file(new FileSlot(document.Root, fileType, read, write, registry[document.Root], freeze)));
                else if (registry.ResourceSlot(type) is { } slot)
                    file(new FileSlot(document.Root, slot, () => variable.Value.AsResource() as FileReference,
                        next => variable.Value = DriverValue.FromResource(type, next), registry[document.Root]));
                else if (variable.Value.AsResource() is FileReference.Managed managed)
                    asset?.Invoke(new(managed.AssetId, document.Root.Id, document.Root.Name, variable.Name));
            }
            if (entry == null) return;
            var owner = node.OwningElement ?? document.Root;
            if (model is IPrefabInstance prefab)
                SnapshotReferences.Visit(prefab, registry, reference => {
                    if (reference.AssetId is { } id && reference.FileSlotType == null)
                        asset?.Invoke(new(id, owner.Id, owner.Name, "overrides"));
                }, (type, read, write, freeze) => file(new FileSlot(owner, type, read, write, entry, freeze)));

            IReadOnlyList<ModelField> fields = model is Driver driver
                ? driver.GetFields()
                : entry.GetFields();
            for (int i = 0; i < fields.Count; i++) {
                var field = fields[i];
                if (!field.IsBound || field.Persist?.Invoke(model) == false) continue;
                if (field.IsWritable && field.Hints.CollectionMember is { } constraint && field.ReadObject(model) is ResourceCollection) {
                    ResourceCollection.VisitFiles(constraint, () => field.ReadObject(model) as ResourceCollection,
                        next => field.WriteObject(model, next),
                        (type, read, write, freeze) => file(new FileSlot(owner, type, read, write, entry, freeze)));
                } else if (field.Hints.File is { SlotType: var slotType } && field.IsWritable) {
                    file(new FileSlot(owner, model, field, slotType, entry));
                } else if (asset != null && field.Type.HasReferences) {
                    field.CollectReferences(model, reference => {
                        if (reference.Kind == ReferenceKind.Asset && reference.AssetId is { } id)
                            asset(new AssetDependency(id, owner.Id, owner.Name, reference.SlotName ?? field.Label));
                    });
                }
            }
        });
    }
}
