using System.Collections;
using System.Collections.Immutable;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

public interface IDrivable {
    DriverStackCollection Drivers { get; }
}

/// <summary>One ordered execution stream. A layer can belong to exactly one stack.</summary>
public sealed class DriverStack : ObservableObject {
    internal DriverStackCollection? Owner { get; private set; }
    ImmutableList<Driver> _operations = [];

    internal void Attach(DriverStackCollection owner) {
        if (Owner != null) throw new InvalidOperationException("Stack already belongs to a model.");
        Owner = owner;
    }

    public ImmutableList<Driver> Operations {
        get => _operations;
        set {
            ArgumentNullException.ThrowIfNull(value);
            if (value == _operations) return;
            if (value.Count > DriverTree.MaxNodes) throw new InvalidOperationException("Driver stack is too large.");
            HashSet<Driver> seen = new(ReferenceEqualityComparer.Instance);
            foreach (var op in value) {
                if (string.IsNullOrWhiteSpace(op.SourceId))
                    throw new InvalidOperationException("Create a driver through the plugin registry before attaching it.");
                if (!seen.Add(op) || op.Parent != null && op.Parent != this)
                    throw new InvalidOperationException("Detach a driver before reparenting it.");
                if (op.Parent == this) continue;
                Owner?.Model?.CheckCycle(op);
            }
            Owner?.BeforeChange(this, new(nameof(Operations)));
            OnPropertyChanging();
            foreach (var old in _operations)
                if (!seen.Contains(old)) old.Parent = null;
            foreach (var op in value) op.Parent = this;
            _operations = value;
            OnPropertyChanged();
            Owner?.Notify(true);
        }
    }
}

/// <summary>Property stacks belong to the host, not the operations. Reading an empty slot does not edit the document.</summary>
public sealed class DriverStackCollection : IEnumerable<KeyValuePair<string, DriverStack>> {
    Dictionary<string, DriverStack>? _items;
    internal ModelNode? Model { get; }
    DriverModel? DriverOwner => Model as DriverModel;
    int _batch;
    bool _pending;
    internal Driver? Operation => DriverOwner?.Operation;
    internal DriverStackCollection Root => DriverOwner?.ParentCollection?.Root ?? this;
    public long Version { get; private set; }
    public long StructureVersion { get; private set; }
    public event Action? Changed;
    internal event PropertyChangingEventHandler? Changing;

    public DriverStackCollection() { }
    internal DriverStackCollection(ModelNode owner) => Model = owner;

    public int Count {
        get {
            if (_items == null) return 0;
            int count = 0;
            foreach (var stack in _items.Values) if (stack.Operations.Count > 0) count++;
            return count;
        }
    }

    public DriverStack For(string key) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _items ??= new(StringComparer.Ordinal);
        if (!_items.TryGetValue(key, out var stack)) {
            stack = new();
            stack.Attach(this);
            _items.Add(key, stack);
        }
        return stack;
    }

    public ImmutableList<Driver> Get(string key) => _items?.GetValueOrDefault(key)?.Operations ?? [];

    public IEnumerator<KeyValuePair<string, DriverStack>> GetEnumerator() {
        if (_items != null)
            foreach (var entry in _items)
                if (entry.Value.Operations.Count != 0) yield return entry;
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal void BeforeChange(object sender, PropertyChangingEventArgs e) {
        Changing?.Invoke(sender, e);
        Model?.ParentNode?.Drivers.BeforeChange(sender, e);
    }

    internal void Notify(bool structure) {
        Version++;
        if (structure) StructureVersion++;
        DriverOwner?.ParentCollection?.Notify(structure);
        if (Model is OwnedModel child) child.Owner?.NotifyChild();
        if (_batch > 0) _pending = true;
        else Changed?.Invoke();
    }

    public IDisposable Batch() => new Edit(Root);

    sealed class Edit : IDisposable {
        DriverStackCollection? _owner;
        internal Edit(DriverStackCollection owner) {
            _owner = owner;
            owner._batch++;
        }
        public void Dispose() {
            if (_owner is not { } owner) return;
            _owner = null;
            if (--owner._batch != 0 || !owner._pending) return;
            owner._pending = false;
            owner.Changed?.Invoke();
        }
    }
}
