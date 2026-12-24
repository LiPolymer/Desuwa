using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;

namespace Desuwa.Framework.Plugins;

public abstract class ModelRegistration {
    delegate void StateCodec(object model, JsonObject data, DriverStateContext context);
    StateCodec? _write, _read;
    List<ModelField>? _fields;
    List<ChildRegistration>? _children;
    List<DriverSlot>? _driverSlots;
    Dictionary<string, DriverSlot>? _driverSlotMap;
    InspectorRegistration? _single, _multi;

    private protected ModelRegistration(string id, Type modelType) => (Id, ModelType) = (id, modelType);

    public string Id { get; }
    public Type ModelType { get; }
    internal bool Published { get; private set; }
    internal List<ReferenceBinding>? References { get; private set; }
    internal IReadOnlyList<ChildRegistration> Children => _children is { } children ? children : [];

    internal void AddReference(ReferenceBinding slot) {
        if (Published)
            throw new InvalidOperationException($"Cannot add a reference to published registration '{Id}'.");
        (References ??= []).Add(slot);
    }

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

    internal void AddInspector(InspectorRegistration inspector, bool multi) {
        ref var current = ref (multi ? ref _multi : ref _single);
        if (Published || current != null)
            throw new InvalidOperationException($"Cannot redefine the inspector for '{Id}'.");
        current = inspector;
    }

    public InspectorRegistration? GetInspector(bool multi) => multi ? _multi : _single;

    internal virtual void Prepare() {
        if (_single == null && _fields is { } fields && fields.Any(f => f.ShowInInspector))
            _single = new(null, (targets, context) => InspectorMount.CreateFields((IDrivable)targets.Single(), fields, context.Services));
    }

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
                else if (field.Setter != null) RejectCollision(data, field, Id);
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
            if (field.Transient || field.Setter == null) continue;
            RejectCollision(data, field, id);
            try {
                var value = field.Read(model);
                if (!field.Accepts(value)) throw new JsonException($"Invalid value for '{id}.{field.Id}'.");
                data.Add(field.Id, value.IsSnapshot ? value.ReadSnapshot() : DriverCodec.WriteValue(value, field.Default.Kind));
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
            if (field.Setter == null || !data.Remove(field.Id, out var node)) continue;
            try {
                field.Write(model, field.Default.IsSnapshot
                    ? DriverValue.Snapshot(node as JsonObject ?? throw new JsonException($"Invalid property '{field.Id}'."))
                    : DriverCodec.ReadValue(node, field.Default.Kind));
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
