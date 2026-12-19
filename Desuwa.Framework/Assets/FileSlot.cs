using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Assets;

public sealed record FileSceneFactory(FileSlotType Type, Func<FileReference, string, SceneDocument> Create);

internal sealed record FileSlotBinding(FileSlotType Type, Func<object, FileReference?> Get, Action<object, FileReference?> Set);

// A live slot is only for the duration of a visit. Cache its immutable value, not the model.
public readonly struct FileSlot {
    readonly object _model;
    readonly FileSlotBinding _binding;

    internal FileSlot(object model, FileSlotBinding binding) => (_model, _binding) = (model, binding);
    public FileSlotType Type => _binding.Type;
    public FileReference? Value => _binding.Get(_model);
    public void Set(FileReference? value) => _binding.Set(_model, value);
}

public static class SceneFiles {
    // Follow the same ownership tree as the serializer, without creating default placements.
    public static void VisitFiles(this PluginRegistry registry, Element root, Action<FileSlot> visit) {
        VisitElement(root);

        void Visit(object model, PluginRegistration entry, bool placement = false) {
            if (entry.Files(placement) is not { } slots)
                return;
            foreach (var slot in slots)
                visit(new FileSlot(model, slot));
        }

        void VisitElement(Element element) {
            Visit(element, registry[element.GetType()]);
            foreach (var modifier in element.Modifiers)
                Visit(modifier, registry[modifier.GetType()]);
            if (element is not IContainer container)
                return;
            Visit(container.Arrangement, registry[container.Arrangement.GetType()]);
            foreach (var (layout, placements) in container.Children.Placements) {
                var entry = registry[layout.GetType()];
                if (layout != container.Arrangement)
                    Visit(layout, entry);
                if (entry.Files(true) != null)
                    foreach (var placement in placements.Values)
                        Visit(placement, entry, placement: true);
            }
            foreach (var child in container.Children)
                VisitElement(child);
        }
    }
}
