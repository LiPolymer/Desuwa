using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Scene;

public sealed class SceneDocument {
    public Guid Id { get; } = Guid.NewGuid();
    public Element Root { get; }

    public SceneDocument(Element root) {
        if (root is not IContainer)
            throw new ArgumentException("A scene root must be a container.", nameof(root));
        if (root.Parent is not null || root.IsDocumentRoot)
            throw new InvalidOperationException("The root already belongs to a scene or container.");

        root.IsDocumentRoot = true;
        Root = root;
    }
}
