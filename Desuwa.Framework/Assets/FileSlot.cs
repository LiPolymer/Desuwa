using Avalonia.Media.Imaging;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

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
    readonly FileSlotBinding _binding;

    internal FileSlot(Element owner, object model, FileSlotBinding binding, ModelRegistration entry) =>
        (ElementId, ElementName, _model, _binding, Registration) = (owner.Id, owner.Name, model, binding, entry);
    public ModelRegistration Registration { get; }
    public Guid ElementId { get; }
    public string ElementName { get; }
    public FileSlotType Type => _binding.Type;
    public FileReference? Value => _binding.Get(_model);
    public void Set(FileReference? value) => _binding.Set(_model, value);
}

public static class SceneFiles {
    // Follow the same ownership tree as the serializer, without creating default placements.
    public static void VisitFiles(this PluginRegistry registry, SceneDocument document, Action<FileSlot> visit) =>
        VisitReferences(registry, document, visit, null);

    // File slots include both external and managed files; the second visitor receives
    // non-file dependencies. No service, path lookup or model lifetime is involved.
    public static void VisitReferences(this PluginRegistry registry, SceneDocument document, Action<FileSlot> file,
        Action<AssetDependency>? asset) {
        VisitElement(document.Root);
        foreach (var variable in document.Variables) VisitDrivers(document.Root, variable);

        void VisitDrivers(Element owner, IDrivable model) {
            foreach (var driver in DriverTree.Walk(model.Drivers))
                if (registry.Find(driver.SourceId) is DriverRegistration registration)
                    Visit(owner, driver, registration);
        }

        void Visit(Element owner, ModelNode model, ModelRegistration? entry) {
            if (model is not Driver) VisitDrivers(owner, model);
            foreach (var child in model.OwnedChildren)
                Visit(owner, child, registry[child.GetType()]);
            if (entry?.References is not { } slots)
                return;
            foreach (var slot in slots) {
                if (slot is FileSlotBinding binding)
                    file(new FileSlot(owner, model, binding, entry));
                else if (asset != null && slot is AssetSlotBinding reference && reference.Get(model) is { } id)
                    asset(new AssetDependency(id, owner.Id, owner.Name, reference.Name));
            }
        }

        void VisitElement(Element element) {
            Visit(element, element, registry[element]);
            foreach (var modifier in element.Modifiers)
                Visit(element, modifier, registry[modifier]);
            if (element is not IContainer container)
                return;
            Visit(element, container.Arrangement, registry[container.Arrangement]);
            foreach (var (layout, placements) in container.Children.Placements) {
                var entry = registry[layout];
                if (layout != container.Arrangement)
                    Visit(element, layout, entry);
                foreach (var child in container.Children)
                    if (placements.TryGetValue(child.Id, out var placement))
                        Visit(child, placement, entry.Placement);
            }
            foreach (var child in container.Children)
                VisitElement(child);
        }
    }
}
