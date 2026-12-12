using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Elements;

public sealed class ElementCollection : OwnedCollection<Element> {
    readonly IContainer _owner;
    readonly Dictionary<Guid, Dictionary<Guid, Placement>> _placements = [];

    public ElementCollection(IContainer owner) {
        if (owner is not Element)
            throw new ArgumentException("A container must be an element.", nameof(owner));
        _owner = owner;
    }

    public void Reparent(Element child) {
        ArgumentNullException.ThrowIfNull(child);
        if (ReferenceEquals(child.Parent, _owner))
            return;

        // Validate the destination before losing the old order and placements.
        CheckReentrancy();
        ValidateChild(child);
        child.Parent?.Children.Remove(child);
        Add(child);
    }

    void ValidateChild(Element child) {
        if (!ReferenceEquals(_owner.Children, this))
            throw new InvalidOperationException("Only the container's own collection can attach children.");
        if (child.IsDocumentRoot)
            throw new InvalidOperationException("A scene root cannot become a child.");
        for (var ancestor = _owner; ancestor is not null; ancestor = ((Element)ancestor).Parent) {
            if (ReferenceEquals(ancestor, child))
                throw new InvalidOperationException("An element cannot contain itself or an ancestor.");
        }
    }

    private protected override void Attach(Element item) {
        if (item.Parent is not null)
            throw new InvalidOperationException("The element already has a parent. Use Reparent to move it.");
        ValidateChild(item);
        item.Parent = _owner;
    }

    private protected override void Detach(Element item) {
        _placements.Remove(item.Id);
        item.Parent = null;
    }

    internal T GetPlacement<T>(Guid childId, Guid arrangementId) where T : Placement, new() {
        if (!_placements.TryGetValue(childId, out var layouts))
            _placements.Add(childId, layouts = []);
        if (!layouts.TryGetValue(arrangementId, out var placement))
            layouts.Add(arrangementId, placement = new T());
        return (T)placement;
    }
}
