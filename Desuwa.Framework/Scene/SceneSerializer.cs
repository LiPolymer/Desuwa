using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Scene;

public sealed class UnsupportedSceneVersionException(int version, SceneDocument? preview)
    : JsonException($"Unsupported scene schema version: {version}.") {
    public SceneDocument? Preview { get; } = preview;
}

public sealed partial class SceneSerializer(PluginRegistry registry) {
    public const int CurrentVersion = 12;
    const int MaxDepth = 256;
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = MaxDepth };

    public byte[] Serialize(SceneDocument document) {
        var data = Extra(document, document);
        data["schemaVersion"] = CurrentVersion;
        data["id"] = document.Id;
        var context = new DriverStateContext(registry);
        context.BeginOwner(document.Id);
        DriverCodec.WriteVariables(data, document.Variables, registry, context);
        ParameterCatalog.Write(document, data);
        data["root"] = WriteElement(document, document.Root, 0, context);
        return JsonSerializer.SerializeToUtf8Bytes(data, Options);
    }

    public SceneDocument Deserialize(ReadOnlyMemory<byte> utf8) {
        var data = Object(JsonNode.Parse(utf8.Span, documentOptions: new JsonDocumentOptions {
            MaxDepth = MaxDepth, AllowDuplicateProperties = false
        }));
        int version = Take<int>(data, "schemaVersion");
        if (version < 1)
            throw new JsonException("Invalid scene version.");
        if (version < CurrentVersion)
            registry.MigrateScene(version, Object(data["root"]));
        var reader = new Reader(registry, legacyAssets: version < 7);
        if (version <= CurrentVersion)
            return reader.Read(data);

        // A newer document may still support preview, never a writable downgrade.
        SceneDocument? preview = null;
        try {
            preview = reader.Read(data);
        } catch (JsonException) {
            // Incompatible future schema. Do not fall back to an older backup.
        }
        throw new UnsupportedSceneVersionException(version, preview);
    }

    // Extension properties live with their model instance, never with a view or a tree index.
    static JsonObject Extra(SceneDocument? document, object model) =>
        document != null && document.Extensions.TryGetValue(model, out var data) ? (JsonObject)data.DeepClone() : [];

    JsonObject WriteRecord(SceneDocument? document, IDrivable model, Guid id, DriverStateContext context) {
        context.BeginOwner(id);
        var data = Extra(document, model);
        data["id"] = id;
        if (model is IMissingModel missing) {
            data["type"] = missing.OriginalType;
        } else {
            var entry = registry[model.GetType()];
            data["type"] = entry.Id;
            entry.WriteState(model, State(data), context: context);
        }
        context.WriteDrivers(data, model);
        return data;
    }

    JsonObject WriteElement(SceneDocument? document, Element element, int depth, DriverStateContext context) {
        if (depth * 2 + 5 > MaxDepth)
            throw new JsonException("Scene nesting exceeds the document limit.");
        var data = WriteRecord(document, element, element.Id, context);
        data["name"] = element.Name;
        data["isEnabled"] = element.IsEnabled;
        if (element.IsLocked)
            data["isLocked"] = true;
        else
            data.Remove("isLocked");
        var modifiers = new JsonArray();
        foreach (var modifier in element.Modifiers) {
            var record = WriteRecord(document, modifier, modifier.Id, context);
            record["isEnabled"] = modifier is MissingModifier missing ? missing.OriginalEnabled : modifier.IsEnabled;
            modifiers.Add(record);
        }
        data["modifiers"] = modifiers;
        if (element is IContainer container) {
            var children = new JsonArray();
            foreach (var child in container.Children)
                children.Add(WriteElement(document, child, depth + 1, context));
            data["children"] = children;
            data["arrangement"] = WriteLayout(document, container, container.Arrangement, context);
            JsonArray? inactive = null;
            foreach (var layout in container.Children.Placements.Keys) {
                if (layout != container.Arrangement)
                    (inactive ??= []).Add(WriteLayout(document, container, layout, context));
            }
            if (inactive != null)
                data["inactiveArrangements"] = inactive;
        }
        return data;
    }

    JsonObject WriteLayout(SceneDocument? document, IContainer parent, Arrangement layout, DriverStateContext context) {
        var data = WriteRecord(document, layout, layout.Id, context);
        var placements = new JsonArray();
        var entry = layout is MissingArrangement ? null : registry[layout].Placement;
        if (parent.Children.Placements.TryGetValue(layout, out var values)) {
            foreach (var child in parent.Children) {
                if (!values.TryGetValue(child.Id, out var placement))
                    continue;
                placements.Add(WritePlacement(document, placement, entry, context, child.Id));
            }
        }
        data["placements"] = placements;
        return data;
    }

    static JsonObject WritePlacement(SceneDocument? document, Placement placement, PlacementRegistration? entry,
        DriverStateContext context, Guid? childId = null) {
        var record = Extra(document, placement);
        if (childId is { } id)
            record["childId"] = id;
        context.BeginOwner();
        entry?.WriteState(placement, State(record), context);
        context.WriteDrivers(record, placement);
        return record;
    }

    sealed class Reader(PluginRegistry registry, SceneDocument? cloneInto = null, bool legacyAssets = false,
        Dictionary<Guid, Guid>? idMap = null, bool clone = false) {
        readonly ConditionalWeakTable<object, JsonObject> _extensions = cloneInto?.Extensions ?? new();
        readonly Dictionary<Guid, Guid>? _clonedElementIds = clone || cloneInto != null || idMap != null ? (idMap ?? []) : null;
        readonly HashSet<Guid> _ids = [];
        readonly HashSet<string> _missing = new(StringComparer.Ordinal);

        internal SceneDocument Read(JsonObject data) {
            var id = Identity(data);
            data.Remove("root", out var node);
            var root = ReadElement(Object(node));
            if (root is not IContainer)
                throw new JsonException("Scene root must be a container.");
            var document = new SceneDocument(root) { Id = id, Extensions = _extensions, MissingTypes = _missing };
            DriverCodec.ReadVariables(data, document.Variables, _ids, registry);
            ParameterCatalog.Read(document, data);
            Keep(document, data);
            return document;
        }

        Guid Identity(JsonObject data) {
            var id = Take<Guid>(data, "id");
            if (id == Guid.Empty || !_ids.Add(id))
                throw new JsonException($"Invalid or duplicate ID '{id}'.");
            return id;
        }

        void Keep(object model, JsonObject data) {
            if (data.Count > 0)
                _extensions.Add(model, data);
        }

        T Model<T>(JsonObject data, Func<IMissingModel> unavailable) where T : class, IDrivable {
            var type = Take<string>(data, "type");
            var entry = registry.Find(type);
            var context = new DriverStateContext(registry, _ids, _clonedElementIds != null);
            T model;
            if (entry == null) {
                if (string.IsNullOrWhiteSpace(type))
                    throw new JsonException("Missing plugin type ID.");
                _missing.Add(type);
                // Opaque pre-tag state cannot be indexed just because its scene was resaved.
                if (legacyAssets)
                    data["$legacyAssets"] = true;
                var missing = unavailable();
                missing.OriginalType = type;
                model = (T)missing;
            } else {
                if (entry is not ModelRegistration<T> registration || typeof(IMissingModel).IsAssignableFrom(entry.ModelType))
                    throw new JsonException($"Unexpected type '{type}' for {typeof(T).Name}.");
                data.Remove("$legacyAssets");
                model = registration.Create();
                entry.ReadState(model, State(data), context: context);
            }
            context.ReadDrivers(data, model);
            return model;
        }

        internal Element ReadElement(JsonObject data) {
            bool container = data.ContainsKey("children");
            var model = Model<Element>(data, container ? static () => new MissingContainer() : static () => new MissingElement());
            var id = Identity(data);
            if (_clonedElementIds == null)
                model.Id = id;
            else
                _clonedElementIds.Add(id, model.Id);
            model.Name = Take<string>(data, "name");
            model.IsEnabled = Take<bool>(data, "isEnabled");
            model.IsLocked = data.ContainsKey("isLocked") && Take<bool>(data, "isLocked");
            foreach (var node in ArrayField(data, "modifiers")) {
                var record = Object(node);
                var modifier = Model<Modifier>(record, static () => new MissingModifier());
                var modifierId = Identity(record);
                if (_clonedElementIds == null)
                    modifier.Id = modifierId;
                else
                    _clonedElementIds[modifierId] = modifier.Id;
                bool enabled = Take<bool>(record, "isEnabled");
                if (modifier is MissingModifier missing)
                    missing.OriginalEnabled = enabled;
                else
                    modifier.IsEnabled = enabled;
                model.Modifiers.Add(modifier);
                if (_clonedElementIds == null && modifier.IsEnabled &&
                    registry.ModifierIssue(model, registry[modifier], modifier) != null)
                    modifier.IsEnabled = false;
                Keep(modifier, record);
            }
            if (model is IContainer parent) {
                HashSet<Guid> children = [];
                foreach (var node in ArrayField(data, "children")) {
                    var child = ReadElement(Object(node));
                    parent.Children.Add(child);
                    children.Add(child.Id);
                }
                data.Remove("arrangement", out var layout);
                parent.Arrangement = ReadLayout(Object(layout), parent, children);
                if (data.ContainsKey("inactiveArrangements")) {
                    foreach (var node in ArrayField(data, "inactiveArrangements"))
                        ReadLayout(Object(node), parent, children);
                }
            } else if (model is not MissingElement &&
                       (container || data.ContainsKey("arrangement") || data.ContainsKey("inactiveArrangements"))) {
                throw new JsonException("A leaf element cannot own a layout or children.");
            }
            Keep(model, data);
            return model;
        }

        Arrangement ReadLayout(JsonObject data, IContainer parent, HashSet<Guid> children) {
            var layout = Model<Arrangement>(data, static () => new MissingArrangement());
            var layoutId = Identity(data);
            if (_clonedElementIds == null)
                layout.Id = layoutId;
            else
                _clonedElementIds[layoutId] = layout.Id;
            var placements = parent.Children.Remember(layout);
            var entry = layout is MissingArrangement ? null : registry[layout].Placement;
            foreach (var node in ArrayField(data, "placements")) {
                var record = Object(node);
                var id = Take<Guid>(record, "childId");
                if (_clonedElementIds != null)
                    id = _clonedElementIds.GetValueOrDefault(id);
                if (!children.Contains(id) || placements.ContainsKey(id))
                    throw new JsonException($"Unknown or duplicate placement for '{id}'.");
                var placement = parent.Children.GetPlacement(id, layout);
                ReadPlacement(record, placement, entry);
            }
            Keep(layout, data);
            return layout;
        }

        internal void ReadPlacement(JsonObject record, Placement placement, PlacementRegistration? entry) {
            var context = new DriverStateContext(registry, _ids, _clonedElementIds != null);
            entry?.ReadState(placement, State(record), context);
            context.ReadDrivers(record, placement);
            Keep(placement, record);
        }
    }
}
