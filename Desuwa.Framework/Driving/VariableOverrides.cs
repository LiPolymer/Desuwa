namespace Desuwa.Framework.Driving;

/// <summary>
/// Session-scoped value overrides for exposed scene variables.
/// Kept separate from <see cref="Scene.SceneDocument"/> so user tweaks never dirty scene JSON.
/// </summary>
public sealed class VariableOverrides {
    readonly Dictionary<Guid, DriverValue> _values = [];

    /// <summary>Raised when a single variable override changes, or with <see langword="null"/> for bulk updates.</summary>
    public event Action<Guid?>? Changed;

    public int Count => _values.Count;

    public bool TryGet(Guid id, out DriverValue value) => _values.TryGetValue(id, out value);

    public bool Contains(Guid id) => _values.ContainsKey(id);

    public Dictionary<Guid, DriverValue> Snapshot() => new(_values);

    public bool Set(Guid id, DriverValue value) {
        if (_values.TryGetValue(id, out var existing) && existing == value)
            return false;
        _values[id] = value;
        Changed?.Invoke(id);
        return true;
    }

    public bool Remove(Guid id) {
        if (!_values.Remove(id))
            return false;
        Changed?.Invoke(id);
        return true;
    }

    public void ReplaceAll(IReadOnlyDictionary<Guid, DriverValue> values) {
        if (_values.Count == values.Count && TryUpdateExisting(values))
            return;
        _values.Clear();
        foreach (var (id, value) in values)
            _values[id] = value;
        Changed?.Invoke(null);
    }

    // Animated prefab inputs normally keep the same keys across frames.
    // Updating existing dictionary values does not invalidate its enumerator.
    bool TryUpdateExisting(IReadOnlyDictionary<Guid, DriverValue> values) {
        bool changed = false;
        foreach (var (id, existing) in _values) {
            if (!values.TryGetValue(id, out var value))
                return false;
            if (existing == value) continue;
            _values[id] = value;
            changed = true;
        }
        if (changed)
            Changed?.Invoke(null);
        return true;
    }

    public void Clear() {
        if (_values.Count == 0)
            return;
        _values.Clear();
        Changed?.Invoke(null);
    }
}
