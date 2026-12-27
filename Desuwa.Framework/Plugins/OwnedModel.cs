using System.Collections.Immutable;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

/// <summary>Document data with a single owner. Identity is optional for fixed fields.</summary>
public abstract class OwnedModel : ModelNode {
    public virtual PresentationActivity Activity => PresentationActivity.Static;
    protected OwnedModel(bool identified = false) {
        if (identified) Id = Guid.NewGuid();
    }

    public Guid? Id { get; internal set; }
    public ModelNode? Owner { get; private set; }
    internal override ModelNode? ParentNode => Owner;
    internal object? Relation { get; private set; }
    internal System.Text.Json.Nodes.JsonObject? Extensions { get; set; }

    /// <summary>Attach a permanent child in its constructor. Replaceable children use OwnedSlot or OwnedList.</summary>
    protected void AttachTo(ModelNode owner) {
        CheckOwner(owner);
        Attach(owner, this);
    }

    internal void CheckOwner(ModelNode owner) {
        ArgumentNullException.ThrowIfNull(owner);
        if (Owner != null) throw new InvalidOperationException("Detach the child from its previous owner first.");
        owner.CheckCycle(this);
    }

    internal void Attach(ModelNode owner, object relation) {
        Owner = owner;
        Relation = relation;
        (owner.AttachedChildren ??= []).Add(this);
    }

    internal void Detach() {
        var children = Owner!.AttachedChildren!;
        children.RemoveAt(children.FindIndex(child => ReferenceEquals(child, this)));
        Owner = null;
        Relation = null;
    }

    protected override void OnPropertyChanging(PropertyChangingEventArgs e) {
        Owner?.Drivers.BeforeChange(this, e);
        base.OnPropertyChanging(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e) {
        base.OnPropertyChanged(e);
        Owner?.NotifyChild();
    }

    internal override void NotifyChild() {
        base.NotifyChild();
        Owner?.NotifyChild();
    }
}

internal interface IOwnedRelation {
    void DetachMissing(object? destination);
}

/// <summary>A nullable, optionally polymorphic child. The wrapper stays with its owner.</summary>
public sealed class OwnedSlot<T>(ModelNode owner) : ObservableObject, IOwnedRelation where T : OwnedModel {
    public T? Value {
        get;
        set {
            if (ReferenceEquals(field, value)) return;
            value?.CheckOwner(owner);
            owner.Drivers.BeforeChange(this, new(nameof(Value)));
            OnPropertyChanging();
            field?.Detach();
            value?.Attach(owner, this);
            field = value;
            OnPropertyChanged();
            owner.NotifyChild();
        }
    }
    void IOwnedRelation.DetachMissing(object? destination) {
        if (!ReferenceEquals(destination, Value)) Value = null;
    }
}

/// <summary>Replace an immutable order atomically; moving an item preserves its drivers and identity.</summary>
public sealed class OwnedList<T>(ModelNode owner) : ObservableObject, IOwnedRelation where T : OwnedModel {
    public ImmutableList<T> Items {
        get;
        set {
            ArgumentNullException.ThrowIfNull(value);
            if (field == value) return;
            HashSet<T> seen = new(ReferenceEqualityComparer.Instance);
            foreach (var item in value) {
                ArgumentNullException.ThrowIfNull(item);
                if (!seen.Add(item)) throw new InvalidOperationException("Duplicate owned child.");
                if (item.Relation != this) item.CheckOwner(owner);
            }
            owner.Drivers.BeforeChange(this, new(nameof(Items)));
            OnPropertyChanging();
            foreach (var item in field)
                if (!seen.Contains(item)) item.Detach();
            foreach (var item in value)
                if (item.Owner == null) item.Attach(owner, this);
            field = value;
            OnPropertyChanged();
            owner.NotifyChild();
        }
    } = [];

    void IOwnedRelation.DetachMissing(object? destination) {
        var next = (ImmutableList<T>)destination!;
        Items = Items.RemoveAll(item => !next.Contains(item, ReferenceEqualityComparer.Instance));
    }
}
