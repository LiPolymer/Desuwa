using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Driving;

/// <summary>Reads or writes the driver stacks of plugin-owned child models within the enclosing operation tree.</summary>
public sealed class DriverStateContext {
    readonly PluginRegistry _registry;
    readonly bool _clone;
    readonly Dictionary<Guid, Guid>? _idMap;
    HashSet<Guid>? _ids;
    internal const int MaxOwnedDepth = 16;
    int _ownedDepth;
    int _nodes;
    int _depth;

    internal DriverStateContext(PluginRegistry registry, HashSet<Guid>? documentIds = null, bool clone = false,
        Dictionary<Guid, Guid>? idMap = null) {
        _registry = registry;
        _ids = documentIds;
        _clone = clone || idMap != null;
        _idMap = idMap;
    }

    // The node budget is per owner; identities are unique across the entire document.
    internal void BeginOwner(Guid? id = null) {
        _nodes = 0;
        if (id is { } value)
            RegisterId(value);
    }

    void RegisterId(Guid id) {
        if (id == Guid.Empty || !(_ids ??= []).Add(id))
            throw new JsonException($"Invalid or duplicate ID '{id}'.");
    }

    // Each child is an independent driver editor root. Keep identity and ownership
    // depth global, but resume the parent's operation budget after the child.
    (int Nodes, int Depth) EnterChild() {
        if (++_ownedDepth > MaxOwnedDepth) throw new JsonException("Owned model nesting is too deep.");
        var parent = (_nodes, _depth);
        _nodes = _depth = 0;
        return parent;
    }

    void LeaveChild((int Nodes, int Depth) parent) {
        (_nodes, _depth) = parent;
        _ownedDepth--;
    }

    internal JsonObject WriteChild(IDrivable owner, OwnedModel model) {
        if (!ReferenceEquals(model.Owner, owner) || _registry[model.GetType()] is not OwnedRegistration entry)
            throw new JsonException("Invalid owned model registration or owner.");
        var parent = EnterChild();
        var record = model.Extensions?.DeepClone().AsObject() ?? new JsonObject();
        record["type"] = entry.Id;
        if (model.Id is { } id) {
            RegisterId(id);
            record["id"] = id;
        }
        var state = State(record);
        entry.WriteState(model, state, this);
        if (state.Count == 0) record.Remove("state");
        WriteDrivers(record, model);
        LeaveChild(parent);
        return record;
    }

    internal T ReadChild<T>(JsonNode? node, T? existing = null) where T : OwnedModel {
        var parent = EnterChild();
        var record = Object(node);
        var type = Take<string>(record, "type");
        if (_registry.Find(type) is not OwnedRegistration entry || !typeof(T).IsAssignableFrom(entry.ModelType) ||
            existing != null && existing.GetType() != entry.ModelType)
            throw new JsonException($"Unexpected owned type '{type}' for {typeof(T).Name}.");
        var child = existing ?? (T)entry.Create();
        if (child.Id.HasValue) {
            var id = Take<Guid>(record, "id");
            RegisterId(id);
            if (!_clone) child.Id = id;
            else if (_idMap != null) _idMap[id] = child.Id.Value;
        } else if (record.ContainsKey("id")) {
            throw new JsonException($"Unexpected identity on '{type}'.");
        }
        var state = State(record);
        entry.ReadState(child, state, this);
        if (state.Count == 0) record.Remove("state");
        ReadDrivers(record, child);
        child.Extensions = record.Count == 0 ? null : record;
        LeaveChild(parent);
        return child;
    }

    public void WriteDrivers(JsonObject record, IDrivable model) {
        if (model is DriverPart part) {
            ValidateFields(part, part.Fields);
            if (part.Fields.Any(f => !f.Transient))
                ModelRegistration.WriteFields(part, State(record), part.Fields, part.Key);
        }
        WriteDrivers(record, model.Drivers);
    }

    public void ReadDrivers(JsonObject record, IDrivable model) {
        ReadDrivers(record, model.Drivers);
        if (model is DriverPart part) {
            ValidateFields(part, part.Fields);
            if (record.ContainsKey("state"))
                ModelRegistration.ReadFields(part, State(record), part.Fields, part.Key);
        }
    }

    internal void WriteDrivers(JsonObject record, DriverStackCollection drivers) {
        if (drivers.Count == 0) {
            record.Remove("drivers");
            return;
        }
        var groups = new JsonObject();
        foreach (var (key, stack) in drivers) {
            ValidateKey(key);
            groups.Add(key, WriteStack(stack));
        }
        record["drivers"] = groups;
    }

    internal void ReadDrivers(JsonObject record, DriverStackCollection target) {
        var groups = record.Remove("drivers", out var node) ? Object(node) : null;
        if (target.Count != 0) {
            foreach (var (key, stack) in target)
                if (groups?.ContainsKey(key) != true)
                    stack.Operations = [];
        }
        if (groups == null) return;
        foreach (var (key, value) in groups) {
            ValidateKey(key);
            target.For(key).Operations = ReadStack(value);
        }
    }

    static void ValidateKey(string key) {
        if (string.IsNullOrWhiteSpace(key))
            throw new JsonException("Missing driver stack key.");
    }

    void Enter(Guid id, string operation) {
        RegisterId(id);
        if (string.IsNullOrWhiteSpace(operation))
            throw new JsonException("Missing driver operation ID.");
        if (++_nodes > DriverTree.MaxNodes || ++_depth > DriverTree.MaxDepth)
            throw new JsonException("Driver tree exceeds its node or nesting limit.");
    }

    JsonArray WriteStack(DriverStack stack) {
        var items = new JsonArray();
        foreach (var driver in stack.Operations)
            items.Add(WriteOperation(driver));
        return items;
    }

    ImmutableList<Driver> ReadStack(JsonNode? node) {
        if (node is not JsonArray { Count: > 0 } array)
            throw new JsonException("Expected a non-empty driver stack.");
        var items = ImmutableList.CreateBuilder<Driver>();
        foreach (var item in array)
            items.Add(ReadOperation(Object(item)));
        return items.ToImmutable();
    }

    internal JsonObject WriteOperation(Driver driver) {
        Enter(driver.Id, driver.SourceId);
        var record = new JsonObject { ["id"] = driver.Id, ["operation"] = driver.SourceId };
        if (!driver.IsEnabled) record["enabled"] = false;
        if (driver.Name != null) record["name"] = driver.Name;
        if (driver is VariableDriver) {
            if (driver.Drivers.Count != 0 || driver.VariableId is not Guid variableId || variableId == Guid.Empty)
                throw new JsonException("Invalid variable operation.");
            if (driver is VariableDriver { PortKind: { } kind }) {
                record["outputId"] = variableId;
                record["portKind"] = DriverCodec.GetKindName(kind);
            } else record["variableId"] = variableId;
        } else {
            var entry = Registration(driver.SourceId);
            if (driver is MissingDriver missing) {
                record["state"] = missing.State.DeepClone();
            } else {
                if (entry == null || entry.ModelType != driver.GetType())
                    throw new JsonException($"Unregistered operation '{driver.SourceId}'.");
                var state = new JsonObject();
                entry.WriteState(driver, state, context: this);
                if (state.Count != 0) record["state"] = state;
            }
            if (driver.Drivers.Count != 0 && entry != null)
                ValidateFields(driver, entry.Parameters);
            WriteDrivers(record, driver);
            JsonObject? stacks = null;
            foreach (var (key, stack) in driver.Containers) {
                if (stack.Operations.Count == 0) continue;
                ValidateContainer(driver, entry, key, stack.Operations.Count);
                (stacks ??= []).Add(key, WriteStack(stack));
            }
            if (stacks != null) record["stacks"] = stacks;
        }
        _depth--;
        return record;
    }

    internal Driver ReadOperation(JsonObject record) {
        var id = Take<Guid>(record, "id");
        var operation = Take<string>(record, "operation");
        Enter(id, operation);
        Driver driver;
        if (operation == DriverSources.Variable) {
            bool wire = record.ContainsKey("outputId");
            var variableId = Take<Guid>(record, wire ? "outputId" : "variableId");
            if (variableId == Guid.Empty)
                throw new JsonException("Invalid variable reference.");
            driver = new VariableDriver(variableId) { PortKind = wire ? DriverCodec.ParseValueKind(Take<string>(record, "portKind")) : null };
        } else {
            var entry = Registration(operation);
            var state = record.Remove("state", out var data) ? Object(data) : new JsonObject();
            if (entry == null) {
                driver = new MissingDriver(operation, state);
            } else {
                driver = entry.Create();
                entry.ReadState(driver, state, context: this);
            }
            ReadDrivers(record, driver);
            if (driver.Drivers.Count != 0 && entry != null)
                ValidateFields(driver, entry.Parameters);
            if (record.Remove("stacks", out var stacks)) {
                foreach (var (key, items) in Object(stacks)) {
                    ValidateContainer(driver, entry, key, items is JsonArray array ? array.Count : 0);
                    if (driver is MissingDriver)
                        driver.AddContainer(key, new DriverStack());
                    driver.GetStack(key).Operations = ReadStack(items);
                }
            }
        }
        if (!_clone) driver.Id = id;
        else if (_idMap != null) _idMap[id] = driver.Id;
        driver.IsEnabled = !record.ContainsKey("enabled") || Take<bool>(record, "enabled");
        driver.Name = record.ContainsKey("name") ? Take<string>(record, "name") : null;
        if (record.Count != 0)
            throw new JsonException($"Unexpected field '{record.First().Key}' on '{operation}'.");
        _depth--;
        return driver;
    }

    DriverRegistration? Registration(string operation) => _registry.Find(operation) switch {
        null => null,
        DriverRegistration driver => driver,
        _ => throw new JsonException($"'{operation}' is not a driver.")
    };

    static void ValidateFields(DriverModel model, IReadOnlyList<ModelField> fields) {
        if (model.Drivers.Count == 0) return;
        foreach (var (key, _) in model.Drivers) {
            if (!fields.Any(p => p.Drivable && p.Id == key))
                throw new JsonException($"Unknown or non-drivable field '{key}' on '{model.GetType().Name}'.");
        }
    }

    static void ValidateContainer(Driver driver, DriverRegistration? registration, string key, int count) {
        ValidateKey(key);
        if (driver.Drivers.Get(key).Count != 0)
            throw new JsonException($"Duplicate stack '{key}' on '{driver.SourceId}'.");
        if (registration == null) return;
        var slot = registration.Stacks.FirstOrDefault(s => s.Id == key)
            ?? throw new JsonException($"Unknown stack '{key}' on '{registration.Id}'.");
        if (slot.MaxCount is { } max && count > max)
            throw new JsonException($"Stack '{key}' exceeds its maximum count.");
    }
}
