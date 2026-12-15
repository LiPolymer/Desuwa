using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Expressions;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Scene;

public sealed class UnsupportedSceneVersionException(int version, SceneDocument? preview)
    : JsonException($"Unsupported scene schema version: {version}.") {
    public SceneDocument? Preview { get; } = preview;
}

public sealed class SceneSerializer(PluginRegistry registry) {
    const int Version = 5;
    const int MaxDepth = 256;
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = MaxDepth };

    public byte[] Serialize(SceneDocument document) {
        var data = Extra(document, document);
        data["schemaVersion"] = Version;
        data["id"] = document.Id;
        data["root"] = WriteElement(document, document.Root, 0);
        if (!document.Variables.IsEmpty) {
            var variables = new JsonArray();
            foreach (var variable in document.Variables)
                variables.Add(new JsonObject { ["id"] = variable.Id, ["name"] = variable.Name,
                    ["value"] = ExpressionState.Write(variable.Body) });
            data["variables"] = variables;
        }
        return JsonSerializer.SerializeToUtf8Bytes(data, Options);
    }

    public SceneDocument Deserialize(ReadOnlyMemory<byte> utf8) {
        var data = Object(JsonNode.Parse(utf8.Span, documentOptions: new JsonDocumentOptions {
            MaxDepth = MaxDepth, AllowDuplicateProperties = false
        }));
        int version = Take<int>(data, "schemaVersion");
        if (version < 1)
            throw new JsonException("Invalid scene version.");
        if (version < Version)
            registry.MigrateScene(version, Object(data["root"]));
        var reader = new Reader(registry);
        if (version <= Version)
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
    static JsonObject Extra(SceneDocument document, object model) =>
        document.Extensions.TryGetValue(model, out var data) ? (JsonObject)data.DeepClone() : [];

    JsonObject WriteRecord(SceneDocument document, object model, Guid id) {
        var data = Extra(document, model);
        data["id"] = id;
        if (model is IMissingModel missing) {
            data["type"] = missing.OriginalType;
        } else {
            var entry = registry[model.GetType()];
            data["type"] = entry.Id;
            entry.WriteState(model, State(data));
        }
        return data;
    }

    JsonObject WriteElement(SceneDocument document, Element element, int depth) {
        if (depth * 2 + 5 > MaxDepth)
            throw new JsonException("Scene nesting exceeds the document limit.");
        var data = WriteRecord(document, element, element.Id);
        data["name"] = element.Name;
        data["isEnabled"] = element.IsEnabled;
        if (element.IsLocked)
            data["isLocked"] = true;
        else
            data.Remove("isLocked");
        var modifiers = new JsonArray();
        foreach (var modifier in element.Modifiers) {
            var record = WriteRecord(document, modifier, modifier.Id);
            record["isEnabled"] = modifier is MissingModifier missing ? missing.OriginalEnabled : modifier.IsEnabled;
            modifiers.Add(record);
        }
        data["modifiers"] = modifiers;
        if (element is IContainer container) {
            var children = new JsonArray();
            foreach (var child in container.Children)
                children.Add(WriteElement(document, child, depth + 1));
            data["children"] = children;
            data["arrangement"] = WriteLayout(document, container, container.Arrangement);
            JsonArray? inactive = null;
            foreach (var layout in container.Children.Placements.Keys) {
                if (layout != container.Arrangement)
                    (inactive ??= []).Add(WriteLayout(document, container, layout));
            }
            if (inactive != null)
                data["inactiveArrangements"] = inactive;
        }
        return data;
    }

    JsonObject WriteLayout(SceneDocument document, IContainer parent, Arrangement layout) {
        var data = WriteRecord(document, layout, layout.Id);
        var placements = new JsonArray();
        var entry = layout is MissingArrangement ? null : registry[layout.GetType()];
        if (parent.Children.Placements.TryGetValue(layout, out var values)) {
            foreach (var child in parent.Children) {
                if (!values.TryGetValue(child.Id, out var placement))
                    continue;
                var record = Extra(document, placement);
                record["childId"] = child.Id;
                entry?.WriteState(placement, State(record), placement: true);
                placements.Add(record);
            }
        }
        data["placements"] = placements;
        return data;
    }

    sealed class Reader(PluginRegistry registry) {
        readonly ConditionalWeakTable<object, JsonObject> _extensions = new();
        readonly HashSet<Guid> _ids = [];
        readonly HashSet<string> _missing = new(StringComparer.Ordinal);

        internal SceneDocument Read(JsonObject data) {
            var id = Identity(data);
            data.Remove("root", out var node);
            var root = ReadElement(Object(node));
            if (root is not IContainer)
                throw new JsonException("Scene root must be a container.");
            var variables = data.ContainsKey("variables") ? ReadVariables(ArrayField(data, "variables")) : [];
            var document = new SceneDocument(root, variables) { Id = id, Extensions = _extensions, MissingTypes = _missing };
            Keep(document, data);
            return document;
        }

        static List<SceneVariable> ReadVariables(JsonArray data) {
            List<SceneVariable> variables = [];
            HashSet<Guid> ids = [];
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var node in data) {
                var record = Object(node);
                var id = Take<Guid>(record, "id");
                var name = Take<string>(record, "name");
                if (id == Guid.Empty || !ids.Add(id) || !names.Add(name))
                    throw new JsonException("Duplicate or invalid scene variable.");
                variables.Add(new SceneVariable(id, name, ExpressionState.Read(record["value"])));
            }
            return variables;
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

        T Model<T>(JsonObject data, Func<IMissingModel> unavailable) where T : class {
            var type = Take<string>(data, "type");
            var entry = registry.Find(type);
            if (entry == null) {
                if (string.IsNullOrWhiteSpace(type))
                    throw new JsonException("Missing plugin type ID.");
                _missing.Add(type);
                var missing = unavailable();
                missing.OriginalType = type;
                return (T)missing;
            }
            if (!typeof(T).IsAssignableFrom(entry.ModelType) || typeof(IMissingModel).IsAssignableFrom(entry.ModelType))
                throw new JsonException($"Unexpected type '{type}' for {typeof(T).Name}.");
            var model = entry.Create<T>();
            entry.ReadState(model, State(data));
            return model;
        }

        Element ReadElement(JsonObject data) {
            bool container = data.ContainsKey("children");
            var model = Model<Element>(data, container ? static () => new MissingContainer() : static () => new MissingElement());
            model.Id = Identity(data);
            model.Name = Take<string>(data, "name");
            model.IsEnabled = Take<bool>(data, "isEnabled");
            model.IsLocked = data.ContainsKey("isLocked") && Take<bool>(data, "isLocked");
            foreach (var node in ArrayField(data, "modifiers")) {
                var record = Object(node);
                var modifier = Model<Modifier>(record, static () => new MissingModifier());
                modifier.Id = Identity(record);
                bool enabled = Take<bool>(record, "isEnabled");
                if (modifier is MissingModifier missing)
                    missing.OriginalEnabled = enabled;
                else
                    modifier.IsEnabled = enabled;
                model.Modifiers.Add(modifier);
                if (modifier.IsEnabled && registry.ModifierIssue(model, registry[modifier.GetType()], modifier) != null)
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
            layout.Id = Identity(data);
            var placements = parent.Children.Remember(layout);
            var entry = layout is MissingArrangement ? null : registry[layout.GetType()];
            foreach (var node in ArrayField(data, "placements")) {
                var record = Object(node);
                var id = Take<Guid>(record, "childId");
                if (!children.Contains(id) || placements.ContainsKey(id))
                    throw new JsonException($"Unknown or duplicate placement for '{id}'.");
                var placement = parent.Children.GetPlacement(id, layout);
                entry?.ReadState(placement, State(record), placement: true);
                Keep(placement, record);
            }
            Keep(layout, data);
            return layout;
        }
    }
}
