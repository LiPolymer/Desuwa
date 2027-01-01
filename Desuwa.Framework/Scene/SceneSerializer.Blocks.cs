using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using static Desuwa.Framework.Scene.SceneJson;

namespace Desuwa.Framework.Scene;

public sealed partial class SceneSerializer {
    internal JsonObject WriteBoard(SceneDocument doc, DriverStateContext context, BlockBoard? selection = null) {
        var board = selection ?? doc.Board;
        if (selection == null) DriverGraph.ValidateAcyclic(doc.Variables.Concat(board.Outputs));
        var detached = new JsonArray();
        foreach (var block in board.Detached) {
            var record = new JsonObject { ["parent"] = block.ParentId, ["index"] = block.Index };
            if (block.Model is Element element) record["element"] = WriteElement(doc, element, 0, context);
            else record["modifier"] = WriteModifiers([(Modifier)block.Model], context, doc.Extensions)[0]!.DeepClone();
            var saved = new JsonArray();
            foreach (var p in block.Placements) {
                var entry = registry.Find(p.LayoutType) as ArrangementRegistration;
                saved.Add(new JsonObject { ["layout"] = p.LayoutId, ["type"] = p.LayoutType,
                    ["placement"] = WritePlacement(doc, p.Value, entry?.Placement, context) });
            }
            record["placements"] = saved;
            detached.Add(record);
        }
        var nodes = new JsonArray();
        foreach (var node in board.Nodes) {
            context.BeginOwner(node.Id);
            var record = new JsonObject { ["id"] = node.Id, ["name"] = node.Name, ["host"] = node.HostId };
            DriverCodec.WriteVariables(record, node.Outputs, registry, context, node.HostId != null);
            nodes.Add(record);
        }
        var layout = new JsonArray();
        foreach (var (key, pos) in board.Layout.OrderBy(p => p.Key.Owner).ThenBy(p => p.Key.Path, StringComparer.Ordinal))
            layout.Add(new JsonObject { ["owner"] = key.Owner, ["path"] = key.Path, ["x"] = pos.X, ["y"] = pos.Y, ["collapsed"] = pos.Collapsed });
        return new JsonObject { ["detached"] = detached, ["nodes"] = nodes, ["layout"] = layout };
    }

    sealed partial class Reader {
        internal BlockBoard ReadBoard(JsonObject data) {
            var blocks = ImmutableList.CreateBuilder<DetachedBlock>();
            foreach (var item in ArrayField(data, "detached")) {
                var record = Object(item);
                ModelNode model = record.Remove("element", out var el) ? ReadElement(Object(el)) : ReadModifier(Object(record["modifier"]));
                var saved = ImmutableArray.CreateBuilder<SavedPlacement>();
                foreach (var child in ArrayField(record, "placements")) {
                    var p = Object(child);
                    var type = Take<string>(p, "type");
                    var entry = registry.Find(type) as ArrangementRegistration;
                    if (entry == null) _missing.Add(type);
                    var placement = entry?.Create().CreatePlacement() ?? new MissingPlacement();
                    ReadPlacement(Object(p["placement"]), placement, entry?.Placement);
                    saved.Add(new(Take<Guid>(p, "layout"), type, placement));
                }
                blocks.Add(new(model, Take<Guid>(record, "parent"), Take<int>(record, "index"), saved.ToImmutable()));
            }
            var nodes = ImmutableList.CreateBuilder<SignalNode>();
            foreach (var item in ArrayField(data, "nodes")) {
                var record = Object(item);
                var id = Identity(record);
                if (_cloneIds != null) id = _cloneIds[id] = Guid.NewGuid();
                var host = record["host"]?.GetValue<Guid>();
                List<SceneVariable> outputs = [];
                DriverCodec.ReadVariables(record, outputs, _ids, registry, _cloneIds, host != null);
                if (outputs.Count == 0) throw new JsonException("A signal node requires an output.");
                nodes.Add(new(id, Take<string>(record, "name"), [.. outputs], host));
            }
            var layout = ImmutableDictionary.CreateBuilder<BlockId, BlockPosition>();
            foreach (var item in ArrayField(data, "layout")) {
                var p = Object(item);
                layout.Add(new(Take<Guid>(p, "owner"), Take<string>(p, "path")),
                    new(DriverCodec.FiniteDouble(p, "x"), DriverCodec.FiniteDouble(p, "y"), Take<bool>(p, "collapsed")));
            }
            return new() { Nodes = nodes.ToImmutable(), Detached = blocks.ToImmutable(), Layout = layout.ToImmutable() };
        }
    }
}
