using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;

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
        return JsonSerializer.SerializeToUtf8Bytes(data, Options);
    }

    public SceneDocument Deserialize(ReadOnlyMemory<byte> utf8) {
        var data = Object(JsonNode.Parse(utf8.Span, documentOptions: new JsonDocumentOptions {
            MaxDepth = MaxDepth, AllowDuplicateProperties = false
        }));
        int version = Take<int>(data, "schemaVersion");
        if (version < 1)
            throw new JsonException("Invalid scene version.");
        if (version is 2 or 3)
            UpgradeFolders(Object(data["root"]), root: true);
        if (version < 5)
            UpgradeLayout(Object(data["root"]), root: true);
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

    // Version 5 moves fixed dimensions to the parent and makes the former clock
    // chrome editable. Unknown plugin state and inactive layout records survive.
    static void UpgradeLayout(JsonObject element, bool root = false) {
        var modifiers = element["modifiers"] as JsonArray ?? throw new JsonException("Expected modifiers.");
        bool background = false;
        foreach (var node in modifiers) {
            var record = Object(node);
            if (record["type"]?.ToString() != "desuwa.core:background")
                continue;
            background = true;
            var state = State(record);
            if (state.Remove("color", out var color))
                state["brush"] = new JsonObject { ["kind"] = "solid", ["color"] = color, ["opacity"] = 1d };
        }
        if (element["type"]?.ToString() == "desuwa.core:clock") {
            if (!background)
                AddModifier("background", new JsonObject {
                    ["brush"] = new JsonObject { ["kind"] = "solid", ["color"] = "#A0202020", ["opacity"] = 1d },
                    ["cornerRadius"] = 12d
                });
            AddModifier("padding", new JsonObject { ["left"] = 24d, ["right"] = 24d, ["top"] = 12d, ["bottom"] = 12d });
        }
        if (element["children"] is not JsonArray children)
            return;

        Dictionary<Guid, (int? Width, int? Height)> sizes = [];
        foreach (var node in children) {
            var child = Object(node);
            UpgradeLayout(child);
            if (child["type"]?.ToString() is not ("desuwa.core:folder-view" or "desuwa.core:container"))
                continue;
            var state = State(child);
            var width = Dimension(state, "width");
            var height = Dimension(state, "height");
            if ((width != null || height != null) && child["id"] is JsonValue id && id.TryGetValue<Guid>(out var key))
                sizes[key] = (width, height);
        }
        if (root && element["type"]?.ToString() == "desuwa.core:container") {
            // Root dimensions were ignored by the desktop viewport.
            State(element).Remove("width");
            State(element).Remove("height");
        }
        if (sizes.Count == 0)
            return;
        bool hasFree = false;
        UpgradePlacements(Object(element["arrangement"]));
        if (element["inactiveArrangements"] is JsonArray inactive)
            foreach (var layout in inactive)
                UpgradePlacements(Object(layout));
        if (!hasFree && element["type"]?.ToString() == "desuwa.core:container") {
            // Retain the former preference for a later switch from Grid/Stack to Free.
            var free = new JsonObject {
                ["id"] = Guid.NewGuid(), ["type"] = "desuwa.core:free", ["placements"] = new JsonArray()
            };
            UpgradePlacements(free);
            if (element["inactiveArrangements"] == null)
                element["inactiveArrangements"] = new JsonArray();
            if (element["inactiveArrangements"] is JsonArray layouts)
                layouts.Add(free);
        }

        void AddModifier(string type, JsonObject state) => modifiers.Add(new JsonObject {
            ["id"] = Guid.NewGuid(), ["type"] = $"desuwa.core:{type}", ["isEnabled"] = true, ["state"] = state
        });

        static int? Dimension(JsonObject state, string key) {
            if (!state.ContainsKey(key))
                return null;
            int value = Take<int>(state, key);
            return value is >= 96 and <= 16384 ? value : throw new JsonException("Invalid legacy dimensions.");
        }

        void UpgradePlacements(JsonObject layout) {
            if (layout["type"]?.ToString() != "desuwa.core:free")
                return;
            hasFree = true;
            var placements = layout["placements"] as JsonArray ?? throw new JsonException("Expected placements.");
            var remaining = new HashSet<Guid>(sizes.Keys);
            foreach (var node in placements) {
                var record = Object(node);
                if (record["childId"] is JsonValue id && id.TryGetValue<Guid>(out var key) && remaining.Remove(key))
                    Apply(State(record), key);
            }
            foreach (var key in remaining) {
                var state = new JsonObject { ["x"] = 0d, ["y"] = 0d };
                Apply(state, key);
                placements.Add(new JsonObject { ["childId"] = key, ["state"] = state });
            }
        }

        void Apply(JsonObject state, Guid key) {
            var (width, height) = sizes[key];
            if (width.HasValue)
                state["width"] = (double)width.Value;
            if (height.HasValue)
                state["height"] = (double)height.Value;
        }
    }

    // Normalize schema 2's mixed containers to schema 3 records before converting
    // built-in directories. Unavailable plugins keep their opaque records intact.
    static void UpgradeFolders(JsonObject element, bool root = false) {
        if (element["children"] is not JsonArray children) {
            UpgradeDirectory(element);
            return;
        }
        foreach (var child in children)
            UpgradeFolders(Object(child));
        if (!element.ContainsKey("sources"))
            return;
        var sources = ArrayField(element, "sources");
        if (sources.Count == 0)
            return;
        bool replace = !root && children.Count == 0 && sources.Count == 1 &&
            element["type"]?.ToString() == "desuwa.core:container";
        var targets = new Dictionary<Guid, JsonObject>();
        for (int i = 0; i < sources.Count; i++) {
            var source = Object(sources[i]);
            sources[i] = null;
            if (source["id"] is not JsonValue id || !id.TryGetValue<Guid>(out var key) || key == Guid.Empty)
                throw new JsonException("Invalid legacy source identity.");
            var target = replace ? element : new JsonObject {
                ["id"] = source["type"]?.ToString() == "desuwa.core:directory" ? key : Guid.NewGuid(),
                ["name"] = $"{element["name"]} · {i + 1}", ["isEnabled"] = true, ["modifiers"] = new JsonArray()
            };
            if (!targets.TryAdd(key, target))
                throw new JsonException("Duplicate legacy source identity.");
            target["type"] = "desuwa.core:source-container";
            target["source"] = source;
            if (replace)
                target.Remove("children");
            else
                children.Add(target);
        }
        SplitLayout(Object(element["arrangement"]), false);
        if (element["inactiveArrangements"] is JsonArray inactive) {
            foreach (var layout in inactive)
                SplitLayout(Object(layout), true);
        }
        foreach (var target in targets.Values)
            UpgradeDirectory(target);

        void SplitLayout(JsonObject layout, bool inactive) {
            var records = layout.ContainsKey("sourcePlacements") ? ArrayField(layout, "sourcePlacements") : null;
            // Never duplicate the document children's placements into a folder.
            var original = ArrayField(layout, "placements");
            var placements = new Dictionary<Guid, JsonArray>();
            foreach (var (id, target) in targets) {
                var copy = replace ? layout : (JsonObject)layout.DeepClone();
                var values = new JsonArray();
                copy["placements"] = values;
                placements.Add(id, values);
                if (replace)
                    continue;
                copy["id"] = Guid.NewGuid();
                if (inactive)
                    ((JsonArray)(target["inactiveArrangements"] ??= new JsonArray())).Add(copy);
                else
                    target["arrangement"] = copy;
                if (placements.Count > 1 && layout["type"]?.ToString() == "desuwa.core:free") {
                    // Stagger additional folders so they aren't completely obscured.
                    int offset = placements.Count - 1;
                    original.Add(new JsonObject {
                        ["childId"] = target["id"]!.GetValue<Guid>(),
                        ["state"] = new JsonObject { ["x"] = offset * 24d, ["y"] = offset * 40d }
                    });
                }
            }
            if (!replace)
                layout["placements"] = original;
            if (records == null)
                return;
            for (int i = 0; i < records.Count; i++) {
                var record = Object(records[i]);
                if (!placements.TryGetValue(Take<Guid>(record, "sourceId"), out var values))
                    throw new JsonException("Unknown legacy placement source.");
                records[i] = null;
                values.Add(record);
            }
        }
    }

    static void UpgradeDirectory(JsonObject element) {
        if (element["type"]?.ToString() != "desuwa.core:source-container" ||
            element["source"] is not JsonObject directory || directory["type"]?.ToString() != "desuwa.core:directory")
            return;

        element["type"] = "desuwa.core:folder-view";
        element.Remove("source");
        if (!Take<bool>(directory, "isEnabled"))
            element["isEnabled"] = false;
        var state = State(element);
        state["width"] ??= 448;
        state["height"] ??= 320;
        var settings = State(directory);
        state["path"] = Take<string>(settings, "path");
        state["sort"] = Take<string>(settings, "sortMode") switch {
            "manual" => "Manual",
            "name" => "Name",
            _ => throw new JsonException("Invalid legacy directory sort mode.")
        };
        if (directory.ContainsKey("order"))
            state["order"] = ArrayField(directory, "order");

        // Prefer the active view. Inactive layouts fill gaps only for keys
        // without a position, e.g. when the active layout was a stack.
        element.Remove("arrangement", out var active);
        ImportLayout(Object(active));
        if (element.ContainsKey("inactiveArrangements")) {
            var inactive = ArrayField(element, "inactiveArrangements");
            for (int i = 0; i < inactive.Count; i++) {
                var layout = Object(inactive[i]);
                inactive[i] = null;
                ImportLayout(layout);
            }
        }

        void ImportLayout(JsonObject layout) {
            var type = layout["type"]?.ToString();
            if (type == "desuwa.core:stack")
                return;
            if (type is not ("desuwa.core:free" or "desuwa.core:grid")) {
                ((JsonArray)(element["legacyArrangements"] ??= new JsonArray())).Add(layout);
                return;
            }
            // The old grid measured 88-DIP square file views plus its spacing.
            double pitch = type == "desuwa.core:grid" ? 88 + Take<double>(State(layout), "spacing") : 0;
            foreach (var node in ArrayField(layout, "placements")) {
                var record = Object(node);
                var key = Take<string>(record, "key");
                var value = State(record);
                if (type == "desuwa.core:grid" && value.ContainsKey("automatic") && Take<bool>(value, "automatic"))
                    continue;
                var positions = Object(state["positions"] ??= new JsonObject());
                if (!positions.ContainsKey(key))
                    positions[key] = type == "desuwa.core:free"
                        ? new JsonArray(Take<double>(value, "x"), Take<double>(value, "y"))
                        : new JsonArray(Take<int>(value, "column") * pitch, Take<int>(value, "row") * pitch);
            }
        }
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

    static JsonObject Object(JsonNode? data) => data as JsonObject ?? throw new JsonException("Expected an object.");

    static JsonObject State(JsonObject record) {
        if (!record.TryGetPropertyValue("state", out var state))
            record["state"] = state = new JsonObject();
        return Object(state);
    }

    static T Take<T>(JsonObject data, string key) =>
        data.Remove(key, out var value) && value is JsonValue scalar && scalar.TryGetValue<T>(out var result)
            ? result : throw new JsonException($"Missing or invalid '{key}'.");

    static JsonArray ArrayField(JsonObject data, string key) =>
        data.Remove(key, out var value) && value is JsonArray array ? array : throw new JsonException($"Expected array '{key}'.");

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
            var document = new SceneDocument(root) { Id = id, Extensions = _extensions, MissingTypes = _missing };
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
