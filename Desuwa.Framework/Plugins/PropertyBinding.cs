using System.ComponentModel;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

/// <summary>Optional transaction hook so continuous or multi-target property edits merge into a single history checkpoint.</summary>
public interface IPropertyEditSession {
    IDisposable BeginEdit(string? description = null);
}

/// <summary>UI-independent property access protocol shared across inspectors, multi-select, parameters, prefabs, and previews.</summary>
public interface IPropertyBinding : IDisposable {
    ModelField Field { get; }
    PropertyType PropertyType => Field.Type;
    object? ValueObject { get; }
    object? DefaultObject { get; }
    bool IsReadOnly { get; }
    bool IsMixed { get; }
    bool IsOverridden { get; }
    bool IsVisible { get; }
    void SetObject(object? value);
    void Reset();
    void BeginEdit();
    void EndEdit();
    void CancelEdit() => EndEdit();
    event Action? Changed;
}

public interface IPropertyBinding<T> : IPropertyBinding {
    new ModelField<T> Field { get; }
    T Value { get; }
    T DefaultValue { get; }
    void Set(T value);
}

/// <summary>Edits a single model's base value directly.</summary>
public sealed class ModelBinding<T> : IPropertyBinding<T> {
    readonly IPropertyEditSession? _editSession;
    IDisposable? _activeEdit;
    int _editDepth;
    T _editSnapshot = default!;
    bool _hasEditSnapshot;
    bool _disposed;

    public IDrivable Model { get; }
    public ModelField<T> Field { get; }
    ModelField IPropertyBinding.Field => Field;

    public ModelBinding(IDrivable model, ModelField<T> field, IPropertyEditSession? editSession = null) {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(field);
        Model = model;
        Field = field;
        _editSession = editSession;
        if (model is INotifyPropertyChanged notify)
            notify.PropertyChanged += OnPropertyChanged;
    }

    public T Value => Field.Read(Model);
    public T DefaultValue => Field.DefaultValue;
    public object? ValueObject => Value;
    public object? DefaultObject => DefaultValue;
    public bool IsReadOnly => !Field.IsWritable;
    public bool IsMixed => false;
    public bool IsOverridden => !Field.TypedType.ValuesEqual(Value, DefaultValue);
    public bool IsVisible => Field.Visible?.Invoke(Model) != false;

    public event Action? Changed;

    public void Set(T value) {
        if (_disposed || IsReadOnly) return;
        var next = Field.Normalize(value);
        if (!Field.Accepts(next)) return;
        var current = Value;
        if (Field.TypedType.ValuesEqual(current, next)) return;
        Field.Write(Model, next);
        // If the model doesn't raise INotifyPropertyChanged synchronously, ensure subscribers stay in sync.
        if (Model is not INotifyPropertyChanged)
            Changed?.Invoke();
    }

    public void SetObject(object? value) {
        if (value is T typed) Set(typed);
        else if (value is null && default(T) is null) Set(default!);
    }

    public void Reset() => Set(DefaultValue);

    public void BeginEdit() {
        if (_disposed) return;
        if (_editDepth++ == 0) {
            _editSnapshot = Value;
            _hasEditSnapshot = true;
            _activeEdit = _editSession?.BeginEdit(Field.Label);
        }
    }

    public void EndEdit() {
        if (_editDepth == 0) return;
        if (--_editDepth == 0) {
            _hasEditSnapshot = false;
            _editSnapshot = default!;
            var edit = _activeEdit;
            _activeEdit = null;
            edit?.Dispose();
        }
    }

    public void CancelEdit() {
        if (_editDepth == 0) return;
        var hasSnapshot = _hasEditSnapshot;
        var snapshot = _editSnapshot;
        _hasEditSnapshot = false;
        _editSnapshot = default!;
        _editDepth = 0;
        var edit = _activeEdit;
        _activeEdit = null;
        try {
            if (!_disposed && !IsReadOnly && hasSnapshot)
                Set(snapshot);
        } finally {
            edit?.Dispose();
        }
    }

    void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (!_disposed)
            Changed?.Invoke();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        if (Model is INotifyPropertyChanged notify)
            notify.PropertyChanged -= OnPropertyChanged;
        _editDepth = 0;
        _hasEditSnapshot = false;
        _editSnapshot = default!;
        var edit = _activeEdit;
        _activeEdit = null;
        edit?.Dispose();
        Changed = null;
    }
}

/// <summary>Edits multiple homogeneous models atomically, reporting mixed values when targets disagree.</summary>
public sealed class MultiBinding<T> : IPropertyBinding<T> {
    readonly IPropertyEditSession? _editSession;
    IDisposable? _activeEdit;
    int _editDepth;
    T[]? _editSnapshot;
    bool _writing;
    bool _disposed;

    public IReadOnlyList<IDrivable> Targets { get; }
    public ModelField<T> Field { get; }
    ModelField IPropertyBinding.Field => Field;

    public MultiBinding(IReadOnlyList<IDrivable> targets, ModelField<T> field, IPropertyEditSession? editSession = null) {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(field);
        if (targets.Count == 0)
            throw new ArgumentException("MultiBinding requires at least one target.", nameof(targets));
        Targets = targets;
        Field = field;
        _editSession = editSession;
        for (int i = 0; i < targets.Count; i++) {
            if (targets[i] is INotifyPropertyChanged notify)
                notify.PropertyChanged += OnPropertyChanged;
        }
    }

    public T Value => Field.Read(Targets[0]);
    public T DefaultValue => Field.DefaultValue;
    public object? ValueObject => Value;
    public object? DefaultObject => DefaultValue;
    public bool IsReadOnly => !Field.IsWritable;

    public bool IsMixed {
        get {
            if (Targets.Count <= 1) return false;
            var first = Field.Read(Targets[0]);
            for (int i = 1; i < Targets.Count; i++) {
                if (!Field.TypedType.ValuesEqual(first, Field.Read(Targets[i])))
                    return true;
            }
            return false;
        }
    }

    public bool IsOverridden {
        get {
            var def = DefaultValue;
            for (int i = 0; i < Targets.Count; i++) {
                if (!Field.TypedType.ValuesEqual(Field.Read(Targets[i]), def))
                    return true;
            }
            return false;
        }
    }

    public bool IsVisible {
        get {
            if (Field.Visible == null) return true;
            for (int i = 0; i < Targets.Count; i++) {
                if (!Field.Visible(Targets[i]))
                    return false;
            }
            return true;
        }
    }

    public event Action? Changed;

    public void Set(T value) {
        if (_disposed || IsReadOnly) return;
        var next = Field.Normalize(value);
        if (!Field.Accepts(next)) return;

        bool anyDiff = false;
        for (int i = 0; i < Targets.Count; i++) {
            if (!Field.TypedType.ValuesEqual(Field.Read(Targets[i]), next)) {
                anyDiff = true;
                break;
            }
        }
        if (!anyDiff) return;

        bool startedBatch = _editDepth == 0;
        if (startedBatch) BeginEdit();
        _writing = true;
        try {
            for (int i = 0; i < Targets.Count; i++) {
                var target = Targets[i];
                if (!Field.TypedType.ValuesEqual(Field.Read(target), next))
                    Field.Write(target, next);
            }
        } catch (Exception writeError) {
            // A setter may mutate before throwing. Roll back the entire gesture, including that target.
            try {
                CancelEdit();
            } catch (Exception rollbackError) {
                throw new AggregateException(writeError, rollbackError);
            }
            throw;
        } finally {
            _writing = false;
            if (startedBatch) EndEdit();
        }
        Changed?.Invoke();
    }

    public void SetObject(object? value) {
        if (value is T typed) Set(typed);
        else if (value is null && default(T) is null) Set(default!);
    }

    public void Reset() => Set(DefaultValue);

    public void BeginEdit() {
        if (_disposed) return;
        if (_editDepth++ == 0) {
            _editSnapshot = new T[Targets.Count];
            for (int i = 0; i < Targets.Count; i++)
                _editSnapshot[i] = Field.Read(Targets[i]);
            _activeEdit = _editSession?.BeginEdit(Field.Label);
        }
    }

    public void EndEdit() {
        if (_editDepth == 0) return;
        if (--_editDepth == 0) {
            _editSnapshot = null;
            var edit = _activeEdit;
            _activeEdit = null;
            edit?.Dispose();
        }
    }

    public void CancelEdit() {
        if (_editDepth == 0) return;
        var snapshot = _editSnapshot;
        _editSnapshot = null;
        _editDepth = 0;
        var edit = _activeEdit;
        _activeEdit = null;
        List<Exception>? failures = null;
        bool restored = false;
        _writing = true;
        try {
            if (_disposed || IsReadOnly || snapshot == null) return;
            for (int i = snapshot.Length - 1; i >= 0; i--) {
                try {
                    var target = Targets[i];
                    if (Field.TypedType.ValuesEqual(Field.Read(target), snapshot[i])) continue;
                    Field.Write(target, snapshot[i]);
                    restored = true;
                } catch (Exception error) {
                    (failures ??= []).Add(error);
                }
            }
        } finally {
            _writing = false;
            edit?.Dispose();
        }
        if (restored || failures != null) Changed?.Invoke();
        if (failures != null) throw new AggregateException(failures);
    }

    void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (!_disposed && !_writing)
            Changed?.Invoke();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        for (int i = 0; i < Targets.Count; i++) {
            if (Targets[i] is INotifyPropertyChanged notify)
                notify.PropertyChanged -= OnPropertyChanged;
        }
        _editDepth = 0;
        _editSnapshot = null;
        var edit = _activeEdit;
        _activeEdit = null;
        edit?.Dispose();
        Changed = null;
    }
}

/// <summary>Edits an instance or parameter override layer without mutating the underlying template model.</summary>
public sealed class OverrideBinding<T> : IPropertyBinding<T> {
    readonly Func<(bool HasOverride, T Value)> _read;
    readonly Action<T> _write;
    readonly Action _clear;
    readonly Action? _unsubscribe;
    readonly IPropertyEditSession? _editSession;
    IDisposable? _activeEdit;
    int _editDepth;
    (bool HadOverride, T Value) _editSnapshot;
    bool _hasEditSnapshot;
    bool _writing;
    bool _disposed;

    public ModelField<T> Field { get; }
    ModelField IPropertyBinding.Field => Field;
    public T DefaultValue { get; }
    public bool IsReadOnly { get; }

    public OverrideBinding(
        ModelField<T> field,
        T defaultValue,
        Func<(bool HasOverride, T Value)> read,
        Action<T> write,
        Action clear,
        Action<Action>? subscribe = null,
        Action<Action>? unsubscribe = null,
        IPropertyEditSession? editSession = null,
        bool isReadOnly = false) {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(clear);
        Field = field;
        DefaultValue = defaultValue;
        _read = read;
        _write = write;
        _clear = clear;
        _editSession = editSession;
        IsReadOnly = isReadOnly;
        if (subscribe != null) {
            subscribe(NotifyChanged);
            if (unsubscribe != null)
                _unsubscribe = () => unsubscribe(NotifyChanged);
        }
    }

    public T Value {
        get {
            var (has, value) = _read();
            return has ? value : DefaultValue;
        }
    }

    public object? ValueObject => Value;
    public object? DefaultObject => DefaultValue;
    public bool IsMixed => false;
    public bool IsOverridden => _read().HasOverride;
    public bool IsVisible => true;

    public event Action? Changed;

    public void Set(T value) {
        if (_disposed || IsReadOnly) return;
        var next = Field.Normalize(value);
        if (!Field.Accepts(next)) return;
        if (Field.TypedType.ValuesEqual(next, DefaultValue)) {
            if (IsOverridden) {
                RunWrite(_clear);
                Changed?.Invoke();
            }
            return;
        }
        if (IsOverridden && Field.TypedType.ValuesEqual(Value, next))
            return;
        RunWrite(() => _write(next));
        Changed?.Invoke();
    }

    public void SetObject(object? value) {
        if (value is T typed) Set(typed);
        else if (value is null && default(T) is null) Set(default!);
    }

    public void Reset() {
        if (_disposed || IsReadOnly || !IsOverridden) return;
        RunWrite(_clear);
        Changed?.Invoke();
    }

    void RunWrite(Action action) {
        _writing = true;
        try {
            action();
        } finally {
            _writing = false;
        }
    }

    public void BeginEdit() {
        if (_disposed) return;
        if (_editDepth++ == 0) {
            _editSnapshot = _read();
            _hasEditSnapshot = true;
            _activeEdit = _editSession?.BeginEdit(Field.Label);
        }
    }

    public void EndEdit() {
        if (_editDepth == 0) return;
        if (--_editDepth == 0) {
            _hasEditSnapshot = false;
            _editSnapshot = default;
            var edit = _activeEdit;
            _activeEdit = null;
            edit?.Dispose();
        }
    }

    public void CancelEdit() {
        if (_editDepth == 0) return;
        var hasSnapshot = _hasEditSnapshot;
        var snapshot = _editSnapshot;
        _hasEditSnapshot = false;
        _editSnapshot = default;
        _editDepth = 0;
        var edit = _activeEdit;
        _activeEdit = null;
        bool restored = false;
        try {
            if (!_disposed && !IsReadOnly && hasSnapshot) {
                var current = _read();
                if (!snapshot.HadOverride) {
                    if (current.HasOverride) {
                        RunWrite(_clear);
                        restored = true;
                    }
                } else if (!current.HasOverride || !Field.TypedType.ValuesEqual(current.Value, snapshot.Value)) {
                    RunWrite(() => _write(snapshot.Value));
                    restored = true;
                }
            }
        } finally {
            edit?.Dispose();
        }
        if (restored && !_disposed)
            Changed?.Invoke();
    }

    public void NotifyChanged() {
        if (!_disposed && !_writing)
            Changed?.Invoke();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _unsubscribe?.Invoke();
        _editDepth = 0;
        _hasEditSnapshot = false;
        _editSnapshot = default;
        var edit = _activeEdit;
        _activeEdit = null;
        edit?.Dispose();
        Changed = null;
    }
}

/// <summary>Edits a local ephemeral preview value without modifying any scene document or history.</summary>
public sealed class PreviewBinding<T> : IPropertyBinding<T> {
    readonly Action<T>? _onChanged;
    T _value;
    bool _disposed;

    public ModelField<T> Field { get; }
    ModelField IPropertyBinding.Field => Field;
    public T DefaultValue { get; }
    public bool IsReadOnly { get; }

    public PreviewBinding(ModelField<T> field, T initial, T defaultValue, Action<T>? onChanged = null, bool isReadOnly = false) {
        ArgumentNullException.ThrowIfNull(field);
        Field = field;
        _value = initial;
        DefaultValue = defaultValue;
        _onChanged = onChanged;
        IsReadOnly = isReadOnly;
    }

    public PreviewBinding(ModelField<T> field, T initial, Action<T>? onChanged = null, bool isReadOnly = false)
        : this(field, initial, field.DefaultValue, onChanged, isReadOnly) { }

    public T Value => _value;
    public object? ValueObject => _value;
    public object? DefaultObject => DefaultValue;
    public bool IsMixed => false;
    public bool IsOverridden => !Field.TypedType.ValuesEqual(_value, DefaultValue);
    public bool IsVisible => true;

    public event Action? Changed;

    public void Set(T value) {
        if (_disposed || IsReadOnly) return;
        var next = Field.Normalize(value);
        if (!Field.Accepts(next) || Field.TypedType.ValuesEqual(_value, next)) return;
        _value = next;
        _onChanged?.Invoke(next);
        Changed?.Invoke();
    }

    public void SetObject(object? value) {
        if (value is T typed) Set(typed);
        else if (value is null && default(T) is null) Set(default!);
    }

    public void Reset() => Set(DefaultValue);

    /// <summary>Synchronizes the local preview value from an external source without firing the write callback.</summary>
    public void Sync(T value) {
        if (_disposed || Field.TypedType.ValuesEqual(_value, value)) return;
        _value = value;
        Changed?.Invoke();
    }

    public void BeginEdit() { }
    public void EndEdit() { }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Changed = null;
    }
}

/// <summary>Bridges an outer nullable/optional <see cref="IPropertyBinding"/> to its non-null inner <see cref="IPropertyBinding{T}"/> editor.</summary>
internal sealed class OptionalInnerBinding<T> : IPropertyBinding<T> {
    readonly IPropertyBinding _outer;
    readonly T _fallback;
    bool _disposed;

    public ModelField<T> Field { get; }
    ModelField IPropertyBinding.Field => Field;

    internal OptionalInnerBinding(IPropertyBinding outer, ModelField<T> field, T fallback) {
        _outer = outer;
        Field = field;
        _fallback = fallback;
        _outer.Changed += OnOuterChanged;
    }

    public T Value => _outer.ValueObject is T t ? t : _fallback;
    public T DefaultValue => _fallback;
    public object? ValueObject => Value;
    public object? DefaultObject => _fallback;
    public bool IsReadOnly => _outer.IsReadOnly;
    public bool IsMixed => _outer.IsMixed;
    public bool IsOverridden => _outer.IsOverridden;
    public bool IsVisible => _outer.IsVisible;

    public event Action? Changed;

    public void Set(T value) => _outer.SetObject(value);
    public void SetObject(object? value) => _outer.SetObject(value);
    public void Reset() => _outer.Reset();
    public void BeginEdit() => _outer.BeginEdit();
    public void EndEdit() => _outer.EndEdit();
    public void CancelEdit() => _outer.CancelEdit();

    void OnOuterChanged() {
        if (!_disposed) Changed?.Invoke();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _outer.Changed -= OnOuterChanged;
        Changed = null;
    }
}
