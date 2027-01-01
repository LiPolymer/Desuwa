using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Editor;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

// UI thread only. Snapshots are read baselines, never replacements for the editor document.
internal sealed class LiveScene : IDisposable {
    readonly SceneSession _session;
    readonly EditorWorkspace _workspace;
    readonly Guid _peer;
    readonly SceneSerializer _serializer;
    readonly SceneObserver _observer;
    readonly List<Snapshot> _snapshots = [];
    sealed record Snapshot(long Revision, byte[] Scene, string Author, string Action);
    bool _dirty = true;
    SceneDocument Document => _session.Document;
    Snapshot Current => _snapshots[^1];
    internal long Revision => Current.Revision;
    internal bool Busy => _workspace.IsDragging || _workspace.EditingStructure || _session.History.IsBusy;

    internal LiveScene(SceneSession session, EditorWorkspace workspace, Guid peer) {
        _session = session;
        _workspace = workspace;
        _peer = peer;
        _serializer = new(session.Registry);
        _observer = new(Document, () => _dirty = true);
        Sync("editor", "attached");
    }

    internal void Sync(string author = "editor", string action = "edit") {
        if (!_dirty) return;
        var bytes = _serializer.Serialize(Document);
        _observer.Arm();
        _dirty = false;
        if (_snapshots.Count > 0 && bytes.AsSpan().SequenceEqual(Current.Scene)) return;
        _snapshots.Add(new(_snapshots.Count == 0 ? 1 : Revision + 1, bytes, author, action));
        if (_snapshots.Count > 16) _snapshots.RemoveAt(0);
    }

    Snapshot At(long revision) => _snapshots.FirstOrDefault(s => s.Revision == revision) ??
        throw new InvalidOperationException($"Unknown or expired revision {revision}. Refresh scene_tree (current {Revision}).");

    internal object Changes(long since) {
        var initial = At(since);
        var previous = Index(initial);
        List<object> changes = [];
        foreach (var snapshot in _snapshots.Where(s => s.Revision > since)) {
            var next = Index(snapshot);
            changes.Add(new { snapshot.Revision, snapshot.Author, snapshot.Action,
                changed = next.Keys.Where(k => !previous.TryGetValue(k, out var old) || !JsonNode.DeepEquals(old, next[k])).ToArray(),
                removed = previous.Keys.Except(next.Keys).ToArray() });
            previous = next;
        }
        return new { revision = Revision, changes };
    }

    static JsonObject Parse(Snapshot snapshot) => JsonNode.Parse(snapshot.Scene, documentOptions: new() { MaxDepth = 256 })!.AsObject();

    // Index direct records, not entire subtrees: a change to a leaf should not flag every ancestor.
    static Dictionary<string, JsonObject> Index(Snapshot snapshot) {
        Dictionary<string, JsonObject> records = [];
        void Visit(JsonObject record) {
            records.Add(record["id"]!.ToString(), record);
            if (record["children"] is not JsonArray children) return;
            for (int i = 0; i < children.Count; i++) {
                var child = children[i]!.AsObject();
                children[i] = child["id"]!.ToString();
                Visit(child);
            }
        }
        var scene = Parse(snapshot);
        var root = scene["root"]!.AsObject();
        scene.Remove("root");
        Visit(root);
        if (scene["blockBoard"]?["detached"] is JsonArray blocks) {
            foreach (var block in blocks.OfType<JsonObject>()) {
                if (block["element"] is not JsonObject element) continue;
                block["element"] = element["id"]!.ToString();
                Visit(element);
            }
        }
        records.Add("scene", scene);
        return records;
    }

    internal object Inspect(string? target) {
        if (target == null) return new { revision = Revision, scene = Parse(Current) };
        var element = Element(target);
        var records = Index(Current);
        JsonNode? placement = null;
        if (element.Parent is Element parent)
            placement = records[parent.Id.ToString()]["arrangement"]?["placements"]?.AsArray()
                .FirstOrDefault(p => p?["childId"]?.ToString() == element.Id.ToString());
        return new { revision = Revision, element = records[element.Id.ToString()], parent = (element.Parent as Element)?.Id, placement };
    }

    internal Element Element(string target) => new PatchExecutor(Document, _session.Registry).Find(target) as Element ??
        throw new ArgumentException("Expected an element ID.");

    internal object Tree(string query) {
        List<object> elements = [];
        void Visit(Element element, bool detached) {
            var type = _session.Registry[element].Id;
            if (element.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || type.Contains(query, StringComparison.OrdinalIgnoreCase))
                elements.Add(new { element.Id, element.Name, type, parent = (element.Parent as Element)?.Id,
                    detached, element.IsEnabled, element.IsLocked, modifiers = element.Modifiers.Select(m => new { m.Id, type = _session.Registry[m].Id }).ToArray() });
            if (element is IContainer container) foreach (var child in container.Children) Visit(child, detached);
        }
        Visit(Document.Root, false);
        foreach (var block in Document.Board.Detached)
            if (block.Model is Element element) Visit(element, true);
        return new { revision = Revision, elements, variables = Document.Variables.Select(v => new { v.Id, v.Name, kind = v.Kind.ToString() }).ToArray() };
    }

    internal void Validate(SceneDocument candidate) {
        var services = _session.Services;
        var files = services.Get<IFileResolver>();
        AuthoringValidation.Verify(candidate, _session.Registry, services.Get<IPrefabResolver>(),
            id => files?.Resolve(new FileReference.Managed(id, "")) != null || services.Get<AssetLibrary>()?.Find(id) != null, Document);
    }

    internal async Task<object> ScriptAsync(string code, long? revision, Action authorize, CancellationToken token) {
        void Check() {
            token.ThrowIfCancellationRequested();
            authorize();
            Sync();
            if (revision != null && revision != Revision)
                throw new InvalidOperationException($"Scene changed. Inspect revision {Revision} before running the script.");
        }
        Check();
        var snapshot = Current;
        object? view = null;
        if (_workspace.Layers.Count != 0) {
            var surface = _workspace.ActiveLayer.Surface;
            surface.UpdateLayout();
            view = new { surface.Bounds.Width, surface.Bounds.Height, elements = SceneFrame.Measure(surface),
                selection = _workspace.Selection.Select(e => e.Id).ToArray() };
        }
        var input = new ScriptInput(snapshot.Revision, snapshot.Scene, AuthoringScript.Relations(_session.Registry), view);
        var output = await AuthoringScript.RunAsync(input, code, revision != null, token);
        Check();
        var patch = output.Operations.Length == 0 ? null : Patch(snapshot.Revision, output.Operations, script: true);
        return output.Report(snapshot.Revision, patch);
    }

    internal PatchResult Patch(long revision, JsonObject[] operations, bool script = false) {
        if (Busy) throw new InvalidOperationException("Editor busy; retry after the gesture ends.");
        Sync();
        var snapshot = At(revision);
        var registry = _session.Registry;
        var candidate = _serializer.Deserialize(Current.Scene);
        var baseline = revision == Revision ? null : new PatchExecutor(_serializer.Deserialize(snapshot.Scene), registry);
        int limit = script ? AuthoringScript.MaxOperations : 256;
        new PatchExecutor(candidate, registry).ApplyBatch(operations, baseline, limit);
        Validate(_serializer.Deserialize(_serializer.Serialize(candidate)));
        var edit = new PatchExecutor(Document, registry);
        void Apply() => _session.History.ApplyAtomic(_peer, _workspace.Selection, () => edit.ApplyBatch(operations, limit: limit));
        if (operations.Any(op => op["op"]!.ToString() is "createElement" or "addModifier" or "instantiatePrefab" or "setArrangement" or "move" or "remove"))
            _workspace.EditStructure(Apply);
        else Apply();
        Sync("agent", script ? "script" : "patch");
        return new(Revision, edit.Aliases);
    }

    internal object Replay(long revision, bool redo) {
        if (Busy) throw new InvalidOperationException("Editor busy.");
        Sync();
        if (revision != Revision) throw new InvalidOperationException($"Refresh revision: current {Revision}.");
        _workspace.Checkpoint();
        var history = _session.History;
        if ((redo ? history.RedoAuthor : history.UndoAuthor) != _peer)
            throw new InvalidOperationException("Only your own top history entry can be replayed.");
        history.Replay(redo, (restore, _) => _workspace.EditStructure(restore));
        _workspace.Checkpoint();
        Sync("agent", redo ? "redo" : "undo");
        return new { revision = Revision };
    }

    public void Dispose() => _observer.Dispose();
}
