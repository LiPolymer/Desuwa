using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>Common document state. Domain-specific edges (layout, modifier and operation
/// order) retain their own lifetimes; these children are inline properties only.</summary>
public abstract class ModelNode : ObservableObject, IDrivable {
    protected ModelNode() => Drivers = new(this);
    public DriverStackCollection Drivers { get; }
    internal List<OwnedModel>? AttachedChildren;
    public IReadOnlyList<OwnedModel> OwnedChildren => AttachedChildren is { } list ? list : [];

    internal event Action? ChildChanged;
    internal virtual void NotifyChild() => ChildChanged?.Invoke();

    internal virtual ModelNode? ParentNode => null;
    internal void CheckCycle(ModelNode child) {
        for (ModelNode? node = this; node != null; node = node.ParentNode)
            if (ReferenceEquals(node, child)) throw new InvalidOperationException("A model cannot contain itself.");
    }

    /// <summary>Attaches a newly created permanent <see cref="OwnedModel"/> child to this node and returns it.</summary>
    protected T AttachOwned<T>(T child) where T : OwnedModel {
        ArgumentNullException.ThrowIfNull(child);
        child.CheckOwner(this);
        child.Attach(this, child);
        return child;
    }
}
