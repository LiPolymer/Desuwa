using System.Text.Json;
using System.Text.Json.Nodes;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.CorePlugin;

internal static class CoreSceneMigration {
    internal static void Upgrade(int version, JsonObject root) {
        // Directory conversion creates folder dimensions consumed by the layout upgrade.
        if (version is 2 or 3)
            UpgradeFolders(root, root: true);
        if (version < 5)
            UpgradeLayout(root, root: true);
        if (version <= 11)
            UpgradeBrushes(root);
    }

    static void UpgradeBrushes(JsonObject element) {
        switch (element["type"]?.ToString()) {
            case "desuwa.core:shape":
                var fill = UpgradeBrush(element, "fill");
                if (element["drivers"] is JsonObject drivers && drivers.Remove("fillColor", out var stack)) {
                    fill["drivers"] = new JsonObject { ["color"] = stack };
                    if (drivers.Count == 0)
                        element.Remove("drivers");
                }
                UpgradeBrush(element, "stroke");
                break;
            case "desuwa.core:art-text":
                UpgradeBrush(element, "fill");
                UpgradeBrush(element, "stroke");
                break;
            case "desuwa.core:audio-visualizer":
                UpgradeBrush(element, "fill");
                UpgradeBrush(element, "peakFill");
                break;
        }
        if (element["modifiers"] is JsonArray modifiers) {
            foreach (var node in modifiers) {
                var modifier = Object(node);
                var key = modifier["type"]?.ToString() switch {
                    "desuwa.core:background" or "desuwa.core:border" => "brush",
                    "desuwa.core:fade-mask" => "mask",
                    "desuwa.core:typography" => "foreground",
                    _ => null
                };
                if (key != null)
                    UpgradeBrush(modifier, key);
            }
        }
        if (element["children"] is JsonArray children)
            foreach (var child in children)
                UpgradeBrushes(Object(child));
    }

    static JsonObject UpgradeBrush(JsonObject host, string key) {
        var state = State(host);
        state.Remove(key, out var value);
        var brush = value == null ? new JsonObject { ["kind"] = "none" } : Object(value);
        var stops = new JsonArray();
        if (brush.Remove("stops", out var legacy)) {
            if (legacy is not JsonArray { Count: >= 2 and <= 64 } items)
                throw new JsonException("Expected 2–64 gradient stops.");
            for (int i = 0; i < items.Count; i++) {
                var stop = Object(items[i]);
                items[i] = null;
                if (!stop.ContainsKey("offset") || !stop.ContainsKey("color"))
                    throw new JsonException("Missing gradient stop fields.");
                stops.Add(new JsonObject {
                    ["type"] = "desuwa.core:brush-stop", ["id"] = Guid.NewGuid(), ["state"] = stop
                });
            }
        }
        brush["stops"] = stops;
        var record = new JsonObject { ["type"] = "desuwa.core:brush", ["state"] = brush };
        state[key] = record;
        return record;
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

        Dictionary<Guid, (int? Width, int? Height)>? sizes = null;
        foreach (var node in children) {
            var child = Object(node);
            UpgradeLayout(child);
            if (child["type"]?.ToString() is not ("desuwa.core:folder-view" or "desuwa.core:container"))
                continue;
            var state = State(child);
            var width = Dimension(state, "width");
            var height = Dimension(state, "height");
            if ((width != null || height != null) && child["id"] is JsonValue id && id.TryGetValue<Guid>(out var key))
                (sizes ??= [])[key] = (width, height);
        }
        if (root && element["type"]?.ToString() == "desuwa.core:container") {
            // Root dimensions were ignored by the desktop viewport.
            State(element).Remove("width");
            State(element).Remove("height");
        }
        if (sizes == null)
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
}
