using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Runtime;

public sealed class ElementContext {
    internal SceneSurface Surface { get; }
    public Element Element { get; }
    public ElementContext? Parent { get; }
    public CancellationToken Lifetime { get; }
    public string? DisplayName => Surface.DisplayName;
    public IServiceProvider Services => Surface.Session.Services;

    internal ElementContext(SceneSurface surface, Element element, ElementContext? parent, CancellationToken lifetime) {
        Surface = surface;
        Element = element;
        Parent = parent;
        Lifetime = lifetime;
    }

    public ElementContext? Find(Guid id) => Lifetime.IsCancellationRequested ? null : Surface.Find(id);
}
