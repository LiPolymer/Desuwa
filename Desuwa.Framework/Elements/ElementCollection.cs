using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Elements;

public sealed class ElementCollection : OwnedCollection<Element> {
    readonly IContainer _owner;
    // Keep inactive layouts while they still own placements. Their IDs alone
    // are insufficient to restore the right plugin and placement state.
    internal Dictionary<Arrangement, Dictionary<Guid, Placement>> Placements { get; } = new(ReferenceEqualityComparer.Instance);
    internal event Action<Placement>? PlacementCreated;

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
        for (IContainer? ancestor = _owner; ancestor is not null; ancestor = ((Element)ancestor).Parent) {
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
        foreach (var placements in Placements.Values)
            placements.Remove(item.Id);
        item.Parent = null;
    }

    internal Dictionary<Guid, Placement> Remember(Arrangement layout) {
        if (!Placements.TryGetValue(layout, out var placements))
            Placements.Add(layout, placements = []);
        return placements;
    }

    internal Placement GetPlacement(Guid childId, Arrangement layout) {
        var placements = Remember(layout);
        if (!placements.TryGetValue(childId, out var placement)) {
            placement = layout.CreatePlacement() ?? throw new System.Text.Json.JsonException("Layout does not support placements.");
            placements.Add(childId, placement);
            PlacementCreated?.Invoke(placement);
        }
        return placement;
    }
}
