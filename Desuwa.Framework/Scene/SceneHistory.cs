using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Framework.Scene;

// A checkpoint covers one user action across all mirrors. Keep live model references,
// not serialized scenes: undoing a nudge must not restart a video or a directory watcher.
public sealed class SceneHistory {
    const int Capacity = 64;
    readonly SceneObserver _observer;
    readonly List<(State Before, State After, Guid? Author)> _edits = [];
    internal bool IsBusy => !_editing || _applying || _transactionDepth != 0;
    internal Guid? UndoAuthor => _position > 0 && _pending == null ? _edits[_position - 1].Author : null;
    internal Guid? RedoAuthor => CanRedo ? _edits[_position].Author : null;
    int _position;
    Element[] _selection = [];
    State? _pending;
    bool _applying;
    bool _editing;
    int _transactionDepth;

    internal SceneHistory(SceneDocument document, bool editing) {
        _editing = editing;
        _observer = new SceneObserver(document, OnChanged) {
            BeforePropertyChange = CaptureProperty,
            BeforeCollectionChange = CaptureCollection
        };
        _observer.Arm();
    }

    public event Action? Changed;
    internal void ObserveBoard() => _observer.Arm();
    public bool CanUndo => _position > 0 || _pending != null;
    public bool CanRedo => _position < _edits.Count && _pending == null;

    internal void SetEditing(bool editing) {
        if (_editing && !editing)
            Checkpoint(_selection);
        _editing = editing;
        _selection = [];
        _observer.Arm();
    }

    void OnChanged() {
        // Ordinary desktop interaction can change the document too (e.g. rearranging
        // folder icons). Never replay an editor checkpoint over subsequent live edits.
        if (!_editing) {
            _edits.Clear();
            _position = 0;
            _pending = null;
        }
        if (!_applying)
            Changed?.Invoke();
    }

    // Models expose immutable values via writable observable properties. Read only
    // the property actually changing, once per operation (not once per pointer move).
    void CaptureProperty(object? sender, PropertyChangingEventArgs args) {
        if (!_editing || _applying || sender == null || args.PropertyName is not { } name)
            return;
        if (sender is IContainer parent && name == nameof(IContainer.Arrangement))
            CaptureCollection(parent.Children);
        if (_pending?.Values.ContainsKey((sender, name)) == true)
            return;
        var property = sender is SceneDocument && name == nameof(SceneDocument.Board)
            ? typeof(SceneDocument).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)
            : sender.GetType().GetProperty(name);
        if (property is { CanRead: true, CanWrite: true } && (property.SetMethod!.IsPublic || sender is SceneDocument))
            (_pending ??= new State(_selection)).Values.Add((sender, name), (property, property.GetValue(sender)));
    }

    void CaptureCollection(INotifyCollectionChanged collection) {
        if (!_editing || _applying)
            return;
        var state = _pending ??= new State(_selection);
        switch (collection) {
            case ElementCollection children when !state.Parents.ContainsKey(children):
                state.Parents.Add(children, new Children(children));
                break;
            case ModifierCollection modifiers when !state.Stacks.ContainsKey(modifiers):
                state.Stacks.Add(modifiers, [.. modifiers]);
                break;
            case VariableCollection variables when !state.Variables.ContainsKey(variables):
                state.Variables.Add(variables, [.. variables]);
                break;
        }
    }

    public void Checkpoint(IReadOnlyList<Element> selection) {
        if (!_editing || _applying || _transactionDepth > 0)
            return;
        CommitCheckpoint(selection);
    }

    /// <summary>
    /// Groups all property and structural edits until disposal into a single undo transaction.
    /// Nested transactions are merged into the outermost transaction.
    /// </summary>
    public IDisposable BeginTransaction(Func<IReadOnlyList<Element>> getSelection) {
        ArgumentNullException.ThrowIfNull(getSelection);
        if (!_editing || _applying)
            return NoopDisposable.Instance;
        if (_transactionDepth == 0)
            CommitCheckpoint(getSelection());
        _transactionDepth++;
        return new TransactionScope(this, getSelection);
    }

    public IDisposable BeginTransaction(IReadOnlyList<Element> selection) =>
        BeginTransaction(() => selection);

    void EndTransaction(Func<IReadOnlyList<Element>> getSelection) {
        if (_transactionDepth == 0)
            return;
        if (--_transactionDepth == 0 && _editing && !_applying)
            CommitCheckpoint(getSelection());
    }

    // The editor owns selection and structural notifications. A rejected batch
    // must restore live references without consuming an undo or dropping redo.
    internal void ApplyAtomic(Guid? author, IReadOnlyList<Element> selection, Action apply, IReadOnlyList<Element>? selectAfter = null) {
        if (IsBusy) throw new InvalidOperationException("Editor is busy.");
        CommitCheckpoint(selection);
        _transactionDepth++;
        try {
            apply();
        } catch {
            _applying = true;
            try {
                _pending?.Restore();
            } finally {
                _pending = null;
                _applying = false;
                _observer.Arm();
                Changed?.Invoke();
            }
            throw;
        } finally {
            _transactionDepth--;
        }
        CommitCheckpoint(selectAfter ?? selection, author);
    }

    void CommitCheckpoint(IReadOnlyList<Element> selection, Guid? author = null) {
        if (!_selection.SequenceEqual(selection))
            _selection = [.. selection];
        if (_pending is not { } before)
            return;

        _pending = null;
        _observer.Arm();
        var after = before.Complete(_selection);
        if (after.HasChanges) {
            _edits.RemoveRange(_position, _edits.Count - _position);
            _edits.Add((before, after, author));
            if (_edits.Count > Capacity)
                _edits.RemoveAt(0);
            _position = _edits.Count;
        }
        Changed?.Invoke();
    }

    sealed class NoopDisposable : IDisposable {
        internal static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class TransactionScope(SceneHistory history, Func<IReadOnlyList<Element>> getSelection) : IDisposable {
        SceneHistory? _history = history;
        public void Dispose() => Interlocked.Exchange(ref _history, null)?.EndTransaction(getSelection);
    }

    // Bracket structural replay just like a normal multi-item reparent. A pure
    // value change keeps the current hosts, inspector controls and picker alive.
    public IReadOnlyList<Element> Replay(bool redo, Action<Action, IReadOnlyList<Element>>? editStructure = null) {
        if (!_editing || _applying || _pending != null || !(redo ? CanRedo : CanUndo))
            throw new InvalidOperationException("No committed edit available in this direction.");
        var state = redo ? _edits[_position].After : _edits[_position - 1].Before;
        _applying = true;
        try {
            if (editStructure != null && (state.ChangesStructure || !_selection.SequenceEqual(state.Selection)))
                editStructure(state.Restore, state.Selection);
            else
                state.Restore();
            _position += redo ? 1 : -1;
            return _selection = state.Selection;
        } finally {
            _applying = false;
            _observer.Arm();
            Changed?.Invoke();
        }
    }

    internal void Dispose() {
        _observer.Dispose();
        _edits.Clear();
        _position = 0;
        _pending = null;
        _selection = [];
        Changed = null;
    }

    sealed class State(Element[] selection) {
        internal Element[] Selection => selection;
        internal readonly Dictionary<(object Model, string Name), (PropertyInfo Property, object? Value)> Values = [];
        internal readonly Dictionary<ElementCollection, Children> Parents = [];
        internal readonly Dictionary<ModifierCollection, Modifier[]> Stacks = [];
        internal readonly Dictionary<VariableCollection, SceneVariable[]> Variables = [];
        List<(object Model, PropertyInfo Property, object? Value)>? _valueRepairs;
        internal bool ChangesStructure => Parents.Count != 0 || Stacks.Count != 0 || Variables.Count != 0 ||
            Values.Keys.Any(key => key.Model is IContainer && key.Name == nameof(IContainer.Arrangement));
        internal bool HasChanges => Values.Count != 0 || ChangesStructure;

        internal State Complete(Element[] next) {
            var result = new State(next);
            foreach (var (key, (property, original)) in Values) {
                var value = property.GetValue(key.Model);
                if (!Equals(value, original))
                    result.Values.Add(key, (property, value));
            }
            if (result.Values.Count != Values.Count) {
                foreach (var (key, (property, original)) in Values) {
                    if (result.Values.ContainsKey(key))
                        continue;
                    Values.Remove(key);
                    // A changed setter may reset a captured property that was
                    // equal at the endpoints. Repair it only if replay does so.
                    if (result.Values.Count != 0)
                        (_valueRepairs ??= []).Add((key.Model, property, original));
                }
                result._valueRepairs = _valueRepairs;
            }
            foreach (var (stack, order) in Stacks) {
                if (stack.SequenceEqual(order))
                    Stacks.Remove(stack);
                else
                    result.Stacks.Add(stack, [.. stack]);
            }
            foreach (var (vars, order) in Variables) {
                if (vars.SequenceEqual(order))
                    Variables.Remove(vars);
                else
                    result.Variables.Add(vars, [.. vars]);
            }
            foreach (var (items, original) in Parents) {
                if (original.Matches(items))
                    Parents.Remove(items);
                else
                    result.Parents.Add(items, new Children(items));
            }
            return result;
        }

        internal void Restore() {
            // Detach from *all* old owners before inserting into any destination.
            foreach (var (items, children) in Parents)
                DetachMissing(items, children.Order);
            foreach (var (stack, order) in Stacks)
                DetachMissing(stack, order);
            foreach (var (vars, order) in Variables)
                DetachMissing(vars, order);
            foreach (var (key, (_, destination)) in Values)
                if (key.Model is IOwnedRelation relation)
                    relation.DetachMissing(destination);
            foreach (var (items, children) in Parents)
                children.RestorePlacements(items);
            // A moved operation can be restored only after leaving its current parent.
            List<IDisposable>? batches = null;
            try {
                foreach (var key in Values.Keys)
                    if (key.Model is DriverStack { Owner: { } owner })
                        (batches ??= []).Add(owner.Batch());
                foreach (var key in Values.Keys)
                    if (key.Model is DriverStack stack)
                        stack.Operations = [];
                foreach (var (key, (property, value)) in Values)
                    property.SetValue(key.Model, value);
            } finally {
                if (batches != null)
                    foreach (var batch in batches) batch.Dispose();
            }
            // In a compound edit a later setter can reset an earlier value (e.g.
            // changing directory after arranging icons). Keep the captured result.
            if (Values.Count > 1) {
                foreach (var (key, (property, value)) in Values)
                    RepairValue(key.Model, property, value);
            }
            if (_valueRepairs != null) {
                foreach (var (model, property, value) in _valueRepairs)
                    RepairValue(model, property, value);
            }
            foreach (var (items, children) in Parents)
                SyncOrder(items, children.Order);
            foreach (var (stack, order) in Stacks)
                SyncOrder(stack, order);
            foreach (var (vars, order) in Variables)
                SyncOrder(vars, order);
        }

        static void RepairValue(object model, PropertyInfo property, object? value) {
            if (!Equals(property.GetValue(model), value))
                property.SetValue(model, value);
        }

        static void DetachMissing<T>(OwnedCollection<T> items, T[] order) where T : class {
            var keep = new HashSet<T>(order, ReferenceEqualityComparer.Instance);
            for (int i = items.Count - 1; i >= 0; --i) {
                if (!keep.Contains(items[i]))
                    items.RemoveAt(i);
            }
        }

        static void SyncOrder<T>(OwnedCollection<T> items, T[] order) where T : class {
            for (int i = 0; i < order.Length; ++i) {
                var item = order[i];
                if (i < items.Count && items[i] == item)
                    continue;
                int current = items.IndexOf(item);
                if (current < 0)
                    items.Insert(i, item);
                else
                    items.Move(current, i);
            }
        }
    }

    sealed class Children {
        internal readonly Element[] Order;
        readonly Dictionary<Arrangement, Dictionary<Guid, Placement>> _layouts = new(ReferenceEqualityComparer.Instance);

        internal Children(ElementCollection items) {
            Order = [.. items];
            // A duplicate may already have staged its placements before insertion.
            foreach (var (layout, slots) in items.Placements) {
                var saved = _layouts[layout] = [];
                foreach (var child in Order) {
                    if (slots.TryGetValue(child.Id, out var placement))
                        saved.Add(child.Id, placement);
                }
            }
        }

        internal bool Matches(ElementCollection items) =>
            items.SequenceEqual(Order) && _layouts.Count == items.Placements.Count &&
            _layouts.All(pair => items.Placements.TryGetValue(pair.Key, out var slots) &&
                slots.Count == pair.Value.Count && pair.Value.All(p => slots.GetValueOrDefault(p.Key) == p.Value));

        internal void RestorePlacements(ElementCollection items) {
            items.Placements.Clear();
            foreach (var (layout, slots) in _layouts)
                items.Placements.Add(layout, new Dictionary<Guid, Placement>(slots));
        }
    }
}
