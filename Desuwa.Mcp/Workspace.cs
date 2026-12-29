using System.Text.Json.Nodes;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;
using Desuwa.Services;

namespace Desuwa.Mcp;

// Only immutable serialized checkpoints survive calls. Preview runtimes never own authoring state.
internal sealed partial class Workspace {
    readonly string _root;
    readonly string _inbox;
    readonly SceneSerializer _serializer;
    readonly AssetLibrary _assets;
    readonly PrefabLibrary _prefabs;
    readonly List<byte[]> _history = [];
    int _cursor;
    long _revision;
    byte[]? _saved;
    byte[] Current => _history[_cursor];
    internal PluginRegistry Registry { get; }

    internal Workspace(string root, PluginRegistry registry) {
        _root = root;
        _inbox = Directory.CreateDirectory(Path.Combine(root, "inbox")).FullName;
        RejectLink(_inbox);
        Registry = registry;
        _serializer = new(registry);
        _assets = new(root, registry);
        _prefabs = new(root, registry);
        Open(null, "Blank", true);
    }

    static void RejectLink(string path) {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Links are not allowed.");
    }

    static string Leaf(string name) {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd(' ', '.') != name)
            throw new ArgumentException("Use a plain file name without directories.");
        return name;
    }

    internal object ListAssets() => new {
        inbox = Directory.EnumerateFiles(_inbox).Select(Path.GetFileName).ToArray(),
        assets = _assets.Entries.Select(a => new { a.Name, a.KindId, value = FileReference.Encode(a.Reference) }).ToArray(),
        drafts = Directory.EnumerateFiles(_root, "*.json").Select(Path.GetFileNameWithoutExtension).ToArray()
    };

    internal async Task<object> Import(string file, CancellationToken token) {
        var path = Path.Combine(_inbox, Leaf(file));
        RejectLink(_inbox);
        RejectLink(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".mp4" or ".webm" or ".mov"))
            throw new ArgumentException("Expected a local image or video.");
        return new { file, value = FileReference.Encode(await _assets.ImportAsync(path, token)) };
    }

    void Check(long revision) {
        if (revision != _revision) throw new InvalidOperationException($"Stale revision. Current revision is {_revision}. Inspect before retrying.");
    }

    object Status() => new { revision = _revision, dirty = Current != _saved, canUndo = _cursor > 0, canRedo = _cursor + 1 < _history.Count };
    internal object Inspect() => new { revision = _revision, status = Status(), scene = JsonNode.Parse(Current, documentOptions: new() { MaxDepth = 256 }) };

    internal object Open(string? name, string template, bool discard) {
        if (_history.Count > 0 && Current != _saved && !discard) throw new InvalidOperationException("Save first or explicitly discard changes.");
        byte[] data;
        if (name != null) {
            var path = Path.Combine(_root, Leaf(name) + ".json");
            RejectLink(path);
            data = File.ReadAllBytes(path);
        } else {
            data = _serializer.Serialize(SceneTemplates.Create(Enum.Parse<SceneTemplate>(template, true)).Document);
        }
        Verify(_serializer.Deserialize(data));
        _history.Clear();
        _history.Add(data);
        _saved = data;
        _cursor = 0;
        _revision++;
        return Status();
    }

    internal object Patch(long revision, JsonObject[] operations) {
        Check(revision);
        if (operations.Length is < 1 or > 256) throw new ArgumentException("Expected 1–256 operations.");
        var candidate = _serializer.Deserialize(Current);
        var edit = new PatchExecutor(candidate, Registry);
        for (int i = 0; i < operations.Length; i++) {
            try { edit.Apply(operations[i]); }
            catch (Exception e) { throw new ArgumentException($"operations[{i}]: {e.Message}", e); }
        }
        var bytes = _serializer.Serialize(candidate);
        Verify(_serializer.Deserialize(bytes));
        _history.RemoveRange(_cursor + 1, _history.Count - _cursor - 1);
        _history.Add(bytes);
        if (_history.Count > 33) _history.RemoveAt(0);
        _cursor = _history.Count - 1;
        _revision++;
        return new { revision = _revision, ids = edit.Aliases };
    }

    internal object Replay(long revision, bool redo) {
        Check(revision);
        int next = _cursor + (redo ? 1 : -1);
        if (next < 0 || next >= _history.Count) throw new InvalidOperationException("No more history.");
        _cursor = next;
        _revision++;
        return Status();
    }

    internal object Validate() {
        Verify(_serializer.Deserialize(Current));
        return Status();
    }

    void Verify(SceneDocument document) {
        if (document.MissingTypes.Count > 0) throw new InvalidDataException(string.Join(", ", document.MissingTypes));
        var variables = document.Variables.Select(v => v.Id).ToHashSet();
        using var scope = new ScopedAssetServices(null, _assets, _prefabs);
        ContentGraph.VisitReferences(document, Registry, hit => {
            var r = hit.Reference;
            if (r.File is FileReference.External) throw new InvalidDataException("Use assets.import instead of external paths.");
            if (r.AssetId is { } asset && _assets.Find(asset) == null) throw new InvalidDataException($"Unknown asset {asset}");
            if (r.Kind == ReferenceKind.Variable && r.TargetId is { } id && !variables.Contains(id))
                throw new InvalidDataException($"Unknown variable {id}");
            if (r.Kind == ReferenceKind.Prefab && r.TargetId is { } prefab && scope.Describe(prefab) == null)
                throw new InvalidDataException($"Unknown prefab {prefab}");
        });
        ContentGraph.Walk(document, Registry, node => {
            if (node.Model is Framework.Modifiers.Modifier { Owner: { } owner } m &&
                ModifierPrefabs.Issue(owner, m, Registry, scope) is { } issue) throw new InvalidDataException(issue);
        });
        var resolved = ParameterCatalog.Resolve(document, Registry).Select(p => p.Id).ToHashSet();
        if (document.Parameters.Any(p => !resolved.Contains(p.Id))) throw new InvalidDataException("Dangling exposed parameter.");
    }

    internal object Save(long revision, string name, bool overwrite) {
        Check(revision);
        var file = Leaf(name) + ".json";
        var temp = Path.Combine(_root, Guid.NewGuid() + ".tmp");
        try {
            File.WriteAllBytes(temp, Current);
            File.Move(temp, Path.Combine(_root, file), overwrite);
        } finally { File.Delete(temp); }
        _saved = Current;
        return new { revision, file };
    }

    internal async Task<object> Export(long revision, string name, CancellationToken token) {
        Check(revision);
        Validate();
        var file = Leaf(name) + WallpaperPackage.Extension;
        var temp = Directory.CreateTempSubdirectory("desuwa-export-");
        try {
            var scenes = new SceneLibrary(temp.FullName, Registry);
            var entry = scenes.ImportSnapshot(Current, name);
            var exporter = new WallpaperPackageService(scenes, _assets, _prefabs);
            var package = Path.Combine(temp.FullName, file);
            await exporter.ExportAsync(entry.Id, package, new(), token);
            File.Move(package, Path.Combine(_root, file));
            return new { revision, file };
        } finally { temp.Delete(true); }
    }
}
