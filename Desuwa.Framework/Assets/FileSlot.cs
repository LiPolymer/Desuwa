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
                if (registry.ResourceSlot(type) is { } slot)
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
                }, (type, read, write) => file(new FileSlot(owner, type, read, write, entry)));

            IReadOnlyList<ModelField> fields = model is Driver driver
                ? driver.GetFields()
                : entry.GetFields();
            for (int i = 0; i < fields.Count; i++) {
                var field = fields[i];
                if (!field.IsBound || field.Persist?.Invoke(model) == false) continue;
                if (field.Hints.Collection is { } constraint && field.IsWritable) {
                    ResourceCollection? Read() => field.ReadObject(model) as ResourceCollection;
                    if (Read() is ResourceCollection.Snapshot list) {
                        for (int j = 0; j < list.Items.Length; j++) {
                            int index = j;
                            ResourceCollection.Snapshot Current() => (ResourceCollection.Snapshot)Read()!;
                            file(new FileSlot(owner, constraint.Files, () => Current().Items[index], next => {
                                var items = Current().Items;
                                field.WriteObject(model, new ResourceCollection.Snapshot(next == null ? items.RemoveAt(index) : items.SetItem(index, next)));
                            }, entry));
                        }
                    } else if (Read() is ResourceCollection.Folder folder) {
                        file(new FileSlot(owner, constraint.FolderSlot, () => new FileReference.External(folder.Path),
                            next => field.WriteObject(model, next is FileReference.External ext ? new ResourceCollection.Folder(ext.Path) : null),
                            entry, snapshot => field.WriteObject(model, snapshot)));
                    }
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
