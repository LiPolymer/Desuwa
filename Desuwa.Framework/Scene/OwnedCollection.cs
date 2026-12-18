using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace Desuwa.Framework.Scene;

// Publish collection changes only after both sides of the ownership link agree.
public abstract class OwnedCollection<T> : ObservableCollection<T> where T : class {
    private protected OwnedCollection() { }

    // Once CollectionChanged fires, a removed child's placements are already gone.
    internal event Action<INotifyCollectionChanged>? Changing;
    internal void PrepareChange() => Changing?.Invoke(this);

    private protected abstract void Attach(T item);
    private protected abstract void Detach(T item);

    protected sealed override void InsertItem(int index, T item) {
        ArgumentNullException.ThrowIfNull(item);
        CheckReentrancy();
        PrepareChange();
        Attach(item);
        base.InsertItem(index, item);
    }

    protected sealed override void SetItem(int index, T item) {
        ArgumentNullException.ThrowIfNull(item);
        T previous = this[index];
        if (ReferenceEquals(previous, item))
            return;

        CheckReentrancy();
        PrepareChange();
        Attach(item);
        Detach(previous);
        base.SetItem(index, item);
    }

    protected sealed override void RemoveItem(int index) {
        CheckReentrancy();
        PrepareChange();
        Detach(this[index]);
        base.RemoveItem(index);
    }

    protected sealed override void ClearItems() {
        CheckReentrancy();
        PrepareChange();
        for (int i = 0; i < Count; i++)
            Detach(this[i]);
        base.ClearItems();
    }

    protected sealed override void MoveItem(int oldIndex, int newIndex) {
        // ObservableCollection removes the source before checking the destination.
        ArgumentOutOfRangeException.ThrowIfNegative(newIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(newIndex, Count);
        PrepareChange();
        base.MoveItem(oldIndex, newIndex);
    }
}
