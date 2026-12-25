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

internal abstract record ReferenceBinding;
internal sealed record FileSlotBinding(FileSlotType Type, Func<object, FileReference?> Get, Action<object, FileReference?> Set) : ReferenceBinding;
internal sealed record AssetSlotBinding(string Name, Func<object, AssetId?> Get) : ReferenceBinding;

public readonly record struct AssetDependency(AssetId Id, Guid ElementId, string ElementName, string SlotName);

// A live slot is only for the duration of a visit. Cache its immutable value, not the model.
public readonly struct FileSlot {
    readonly object _model;
    readonly FileSlotBinding? _binding;
    readonly ModelField? _field;
    readonly FileSlotType _type;

    internal FileSlot(Element owner, object model, FileSlotBinding binding, ModelRegistration entry) {
        ElementId = owner.Id;
        ElementName = owner.Name;
        _model = model;
        _binding = binding;
        _field = null;
        _type = binding.Type;
        Registration = entry;
    }

    internal FileSlot(Element owner, IDrivable model, ModelField field, FileSlotType type, ModelRegistration entry) {
        ElementId = owner.Id;
        ElementName = owner.Name;
        _model = model;
        _binding = null;
        _field = field;
        _type = type;
        Registration = entry;
    }

    public ModelRegistration Registration { get; }
    public Guid ElementId { get; }
    public string ElementName { get; }
    public FileSlotType Type => _type;
    public FileReference? Value => _binding != null
        ? _binding.Get(_model)
        : _field!.ReadObject((IDrivable)_model) as FileReference;

    public void Set(FileReference? value) {
        if (_binding != null)
            _binding.Set(_model, value);
        else
            _field!.WriteObject((IDrivable)_model, value);
    }
}

public static class SceneFiles {
    // Follow the same unified ownership tree as ContentGraph, supporting both Properties.File/Asset fields
    // and legacy FileSlot/AssetSlot bindings without double-counting.
    public static void VisitFiles(this PluginRegistry registry, SceneDocument document, Action<FileSlot> visit) =>
        VisitReferences(registry, document, visit, null);

    public static void VisitReferences(this PluginRegistry registry, SceneDocument document, Action<FileSlot> file,
        Action<AssetDependency>? asset) {
        ContentGraph.Walk(document, registry, node => {
            var model = node.Model;
            var entry = node.Registration;
            if (entry == null) return;
            var owner = node.OwningElement ?? document.Root;
            if (model is PrefabElement prefab)
                SnapshotReferences.Visit(prefab, registry, reference => {
                    if (reference.AssetId is { } id && reference.FileSlotType == null)
                        asset?.Invoke(new(id, owner.Id, owner.Name, "overrides"));
                }, binding => file(new FileSlot(owner, model, binding, entry)));

            HashSet<FileSlotType>? coveredFileSlots = null;

            // 1. PropertyType<T> fields carrying FileHints / Asset ReferenceAdapter
            IReadOnlyList<ModelField> fields = model is Driver driver
                ? driver.GetFields()
                : entry.GetFields();
            for (int i = 0; i < fields.Count; i++) {
                var field = fields[i];
                if (!field.IsBound || field.Persist?.Invoke(model) == false) continue;
                if (field.Hints.File is { SlotType: var slotType } && field.IsWritable) {
                    (coveredFileSlots ??= []).Add(slotType);
                    file(new FileSlot(owner, model, field, slotType, entry));
                } else if (asset != null && field.Type.HasReferences) {
                    field.CollectReferences(model, reference => {
                        if (reference.Kind == ReferenceKind.Asset && reference.AssetId is { } id)
                            asset(new AssetDependency(id, owner.Id, owner.Name, reference.SlotName ?? field.Label));
                    });
                }
            }

            // 2. Legacy FileSlot / AssetSlot bindings (skip file slots already represented by a Properties.File field)
            if (entry.References is not { } slots)
                return;
            foreach (var slot in slots) {
                if (slot is FileSlotBinding binding) {
                    if (coveredFileSlots?.Contains(binding.Type) == true)
                        continue;
                    file(new FileSlot(owner, model, binding, entry));
                } else if (asset != null && slot is AssetSlotBinding reference && reference.Get(model) is { } id) {
                    asset(new AssetDependency(id, owner.Id, owner.Name, reference.Name));
                }
            }
        });
    }
}
