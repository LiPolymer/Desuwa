using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Ponder;

namespace Desuwa.Framework.Plugins;

public abstract class ModelRegistration {
    delegate void StateCodec(object model, JsonObject data, DriverStateContext context);
    StateCodec? _write, _read;
    List<ModelField>? _fields;
    List<ChildRegistration>? _children;
    List<DriverSlot>? _driverSlots;
    Dictionary<string, DriverSlot>? _driverSlotMap;
    List<PonderDefinition>? _ponders;

    private protected ModelRegistration(string id, Type modelType) => (Id, ModelType) = (id, modelType);

    public string Id { get; }
    public string PluginId { get; internal set; } = string.Empty;
    public Type ModelType { get; }
    public string? InspectorTitle { get; internal set; }
    /// <summary>Optional usage notes for authors, including units, conventions and examples.</summary>
    public string? AuthoringHelp { get; internal set; }
    internal bool Published { get; private set; }
    internal IReadOnlyList<ChildRegistration> Children => _children is { } children ? children : [];
    internal bool HasAutoInspector => this is not DriverRegistration && _fields is { } fields && fields.Any(f => f.ShowInInspector);

    internal void AddChild(ChildRegistration child) {
        ModelField.ValidateKey(child.Key);
        if (Published || HasKey(child.Key))
            throw new InvalidOperationException($"Cannot redefine child '{Id}.{child.Key}'.");
        (_children ??= []).Add(child);
    }

    bool HasKey(string key) => _children?.Any(c => c.Key == key) == true ||
        _fields?.Any(f => f.Id == key) == true || _driverSlotMap?.ContainsKey(key) == true;

    internal void AddField(ModelField field) {
        if (Published || HasKey(field.Id))
            throw new InvalidOperationException($"Cannot redefine field '{Id}.{field.Id}'.");
        (_fields ??= []).Add(field);
    }

    internal void SetFieldEditor<TValue>(string fieldId, PropertyEditorKey<TValue> editorKey) {
        if (Published)
            throw new InvalidOperationException($"Cannot configure editor on published registration '{Id}'.");
        if (_fields != null) {
            for (int i = 0; i < _fields.Count; i++) {
                if (_fields[i].Id == fieldId) {
                    if (_fields[i] is not ModelField<TValue> typed)
                        throw new InvalidOperationException($"Field '{Id}.{fieldId}' is not of type '{typeof(TValue).Name}'.");
                    _fields[i] = typed.WithType(typed.TypedType.WithEditorKey(editorKey));
                    return;
                }
            }
        }
        throw new InvalidOperationException($"Field '{fieldId}' is not registered on '{Id}'.");
    }

    public IReadOnlyList<ModelField> GetFields() => _fields is { } fields ? fields : [];

    internal void AddDriverSlot(DriverSlot slot) {
        if (Published)
            throw new InvalidOperationException($"Cannot add a driver slot to published registration '{Id}'.");
        _driverSlotMap ??= new(StringComparer.Ordinal);
        if (_children?.Any(c => c.Key == slot.Id) == true ||
            _fields?.Any(f => f.Id == slot.Id && !f.Drivable) == true || !_driverSlotMap.TryAdd(slot.Id, slot))
            throw new InvalidOperationException($"Duplicate driver slot '{slot.Id}' on '{Id}'.");
        (_driverSlots ??= []).Add(slot);
    }

    public IReadOnlyList<DriverSlot> GetDriverSlots() => _driverSlots is { } slots ? slots : [];
    internal IReadOnlyDictionary<string, DriverSlot>? GetDriverSlotMap() => _driverSlotMap;
    public IReadOnlyList<PonderDefinition> Ponders => _ponders is { } ponders ? ponders : [];

    internal void AddPonder(PonderDefinition ponder) {
        if (Published)
            throw new InvalidOperationException($"Cannot add a ponder to published registration '{Id}'.");
        if (_ponders?.Any(p => string.Equals(p.Id, ponder.Id, StringComparison.Ordinal)) == true)
            throw new InvalidOperationException($"Duplicate ponder '{ponder.Id}' on '{Id}'.");
        (_ponders ??= []).Add(ponder);
    }

    internal virtual void Prepare() { }
    internal virtual void Publish() => Published = true;

    internal void AddState<T>(Action<T, JsonObject, DriverStateContext> write, Action<T, JsonObject, DriverStateContext> read) where T : class {
        if (Published || _write != null)
            throw new InvalidOperationException($"Cannot redefine state for '{Id}'.");
        _write = (model, data, context) => write((T)model, data, context);
        _read = (model, data, context) => read((T)model, data, context);
    }

    internal void WriteState(IDrivable model, JsonObject data, DriverStateContext context) {
        if (_write != null) InvokeCodec(_write, model, data, context);
        if (_fields != null) WriteFields(model, data, _fields, Id);
        if (_children != null) {
            foreach (var child in _children) {
                if (data.ContainsKey(child.Key)) throw new JsonException($"Reserved child '{Id}.{child.Key}'.");
                data.Add(child.Key, child.Write(model, context));
            }
        }
    }

    internal void ReadState(IDrivable model, JsonObject data, DriverStateContext context) {
        // Reserve persisted keys before passing the remaining state to the plugin.
        if (_fields != null) ReadFields(model, data, _fields, Id, retainTransient: _read != null);
        if (_children != null) {
            foreach (var child in _children)
                if (data.Remove(child.Key, out var value)) child.Read(model, context, value);
        }
        if (_read != null) {
            InvokeCodec(_read, model, data, context);
            if (_children != null)
                foreach (var child in _children)
                    if (data.ContainsKey(child.Key)) throw new JsonException($"Reserved child '{Id}.{child.Key}'.");
            if (_fields == null || data.Count == 0) return;
            foreach (var field in _fields) {
                if (field.Transient) data.Remove(field.Id);
                else if (field.IsWritable && field.ShouldPersist(model)) RejectCollision(data, field, Id);
            }
        } else if (this is DriverRegistration && data.Count != 0) {
            // Scene records retain unknown extension fields; standalone driver records cannot.
            throw new JsonException($"Unknown field '{data.First().Key}' on '{Id}'.");
        }
    }

    void InvokeCodec(StateCodec codec, IDrivable model, JsonObject data, DriverStateContext context) {
        try {
            codec(model, data, context);
        } catch (Exception e) when (InvalidState(e)) {
            throw new JsonException($"Invalid state for '{Id}'.", e);
        }
    }

    internal static void WriteFields(IDrivable model, JsonObject data, IReadOnlyList<ModelField> fields, string id) {
        for (int i = 0; i < fields.Count; i++) {
            var field = fields[i];
            if (!field.IsWritable || !field.ShouldPersist(model)) continue;
            RejectCollision(data, field, id);
            try {
                data.Add(field.Id, field.EncodeValue(model));
            } catch (Exception e) when (InvalidState(e)) {
                throw new JsonException($"Invalid value for '{id}.{field.Id}'.", e);
            }
        }
    }

    internal static void ReadFields(IDrivable model, JsonObject data, IReadOnlyList<ModelField> fields, string id,
        bool retainTransient = false) {
        for (int i = 0; i < fields.Count; i++) {
            var field = fields[i];
            if (field.Transient) {
                if (!retainTransient) data.Remove(field.Id);
                continue;
            }
            if (!field.IsWritable || !field.ShouldPersist(model) || !data.Remove(field.Id, out var node)) continue;
            try {
                field.DecodeValue(model, node);
            } catch (Exception e) when (InvalidState(e)) {
                throw new JsonException($"Invalid value for '{id}.{field.Id}'.", e);
            }
        }
    }

    static void RejectCollision(JsonObject data, ModelField field, string id) {
        if (data.ContainsKey(field.Id))
            throw new JsonException($"State key '{id}.{field.Id}' is reserved by a persisted field.");
    }

    static bool InvalidState(Exception e) => e is InvalidOperationException or FormatException or OverflowException
        or ArgumentException or KeyNotFoundException;
}

internal interface IModelFactory {
    IDrivable Create();
}

public abstract class ModelRegistration<T> : ModelRegistration, IModelFactory where T : class, IDrivable {
    readonly Func<T> _factory;

    private protected ModelRegistration(string id, Type type, Func<T> factory) : base(id, type) => _factory = factory;

    public virtual T Create() => _factory();
    IDrivable IModelFactory.Create() => Create();
}
