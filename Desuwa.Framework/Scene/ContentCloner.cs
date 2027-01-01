using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Scene;

/// <summary>
/// Unified schema-driven deep cloning with fresh internal identity generation and scoped reference remapping.
/// References inside the cloned scope are remapped to their new IDs; external references are preserved
/// (or rewritten via <see cref="ExternalIdRemap"/> / <see cref="FileRemap"/>).
/// </summary>
public sealed class CloneContext(PluginRegistry registry) {
    readonly Dictionary<Guid, Guid> _idMap = [];
    readonly SceneSerializer _serializer = new(registry);

    public PluginRegistry Registry => registry;
    public IReadOnlyDictionary<Guid, Guid> IdMap => _idMap;
    internal Dictionary<Guid, Guid> CloneIds => _idMap;
    public Func<Guid, Guid?>? ExternalIdRemap { get; init; }
    public Func<FileReference?, FileReference?>? FileRemap { get; init; }
    public SceneDocument? TargetDocument { get; init; }

    public void MapId(Guid oldId, Guid newId) {
        if (oldId != Guid.Empty && newId != Guid.Empty)
            _idMap[oldId] = newId;
    }

    Guid? ResolveId(Guid id) {
        if (id == Guid.Empty) return null;
        if (_idMap.TryGetValue(id, out var mapped)) return mapped;
        return ExternalIdRemap?.Invoke(id);
    }

    public T Clone<T>(T source, SceneDocument? sourceDocument = null) where T : ModelNode {
        ArgumentNullException.ThrowIfNull(source);
        ModelNode clone = source switch {
            Element element => CloneElement(element, sourceDocument),
            Modifier modifier => CloneModifier(modifier),
            OwnedModel owned => CloneOwned(owned),
            Driver driver => DriverCodec.Clone(driver, registry, _idMap),
            SceneVariable variable => CloneVariable(variable),
            Arrangement layout => CloneStandalone(layout),
            Placement placement => CloneStandalone(placement),
            _ => throw new NotSupportedException($"Cloning '{source.GetType().Name}' is not supported.")
        };
        RemapReferences(clone);
        return (T)clone;
    }

    public SceneDocument CloneDocument(SceneDocument source) {
        ArgumentNullException.ThrowIfNull(source);
        var copy = _serializer.CloneDocument(source, _idMap);
        foreach (var variable in copy.Variables)
            RemapReferences(variable);
        RemapReferences(copy.Root);
        copy.Board = RemapBoard(copy.Board);
        // Preserve dormant and unresolved declarations: they remain repairable in the editor.
        copy.Parameters = copy.Parameters.ConvertAll(p => p with {
            Id = ResolveId(p.Id) ?? p.Id,
            Target = RemapParameterTarget(p.Target)
        });
        return copy;
    }

    /// <summary>
    /// Clones an element subtree together with all transitively referenced variables from
    /// <paramref name="sourceDocument"/>, assigning fresh IDs and remapping internal variable references.
    /// </summary>
    public (Element Element, List<SceneVariable> Variables) CloneSubtreeWithVariables(
        SceneDocument sourceDocument,
        Element root,
        Func<SceneVariable, string>? renameVariable = null) {
        ArgumentNullException.ThrowIfNull(sourceDocument);
        ArgumentNullException.ThrowIfNull(root);

        // Same-scene copies keep existing signal links. A different document needs
        // the complete upstream graph with its own local identities.
        var target = TargetDocument ?? sourceDocument;
        var (variables, board) = target == sourceDocument
            ? (ContentGraph.VariableClosure([root], sourceDocument, registry), BlockBoard.Empty)
            : BlockSelection.Collect(sourceDocument, root, registry);
        var clone = CloneContent(sourceDocument, root, variables, board, renameVariable);
        target.Board = target == sourceDocument ? CopyLayout(target.Board) : MergeBoard(target.Board, clone.Board);
        return (clone.Element, clone.Variables);
    }

    internal (Element Element, List<SceneVariable> Variables, BlockBoard Board) CloneContent(
        SceneDocument source, Element root, IReadOnlyList<SceneVariable> variables, BlockBoard board,
        Func<SceneVariable, string>? renameVariable, HashSet<Guid>? externalRoots = null) {
        var locals = new List<SceneVariable>(variables.Count);
        foreach (var variable in variables) {
            var copy = CloneVariable(variable);
            if (renameVariable != null) copy.Name = renameVariable(variable);
            locals.Add(copy);
        }
        var element = CloneElement(root, source);
        var signals = _serializer.CloneBoardInto(source, board, TargetDocument ?? source, _idMap);
        var skip = externalRoots is { Count: > 0 } ? externalRoots.Select(id => _idMap[id]).ToHashSet() : null;
        foreach (var variable in locals) RemapReferences(variable, skip);
        RemapReferences(element, skip);
        return (element, locals, RemapBoard(signals, skip));
    }

    internal DetachedBlock CloneDetached(SceneDocument document, DetachedBlock source) {
        var board = _serializer.CloneBoardInto(document, new() { Detached = [source] }, document, _idMap);
        return RemapBoard(board).Detached[0];
    }

    internal static BlockBoard MergeBoard(BlockBoard target, BlockBoard added) => added.IsEmpty ? target : target with {
        Nodes = target.Nodes.AddRange(added.Nodes),
        Detached = target.Detached.AddRange(added.Detached),
        Layout = target.Layout.AddRange(added.Layout)
    };

    internal BlockBoard CopyLayout(BlockBoard board) {
        if (board.Layout.IsEmpty) return board;
        var layout = board.Layout.ToBuilder();
        foreach (var (key, position) in board.Layout)
            if (_idMap.ContainsKey(key.Owner)) layout[RemapBlockId(key)] = position;
        return layout.Count == board.Layout.Count ? board : board with { Layout = layout.ToImmutable() };
    }

    BlockId RemapBlockId(BlockId key) {
        var path = key.Path;
        // Placement addresses start with @<layout GUID>, possibly followed by owned fields.
        if (path.Length >= 37 && path[0] == '@' && Guid.TryParseExact(path.AsSpan(1, 36), "D", out var layout) &&
            ResolveId(layout) is { } mapped) path = $"@{mapped:D}{path[37..]}";
        return new(ResolveId(key.Owner) ?? key.Owner, path);
    }

    BlockBoard RemapBoard(BlockBoard board, HashSet<Guid>? skip = null) {
        if (board.IsEmpty) return board;
        foreach (var output in board.Outputs) RemapReferences(output, skip);
        foreach (var block in board.Detached) {
            RemapReferences(block.Model, skip);
            foreach (var placement in block.Placements) RemapReferences(placement.Value, skip);
        }
        return board with {
            Nodes = board.Nodes.ConvertAll(node => node.HostId is { } host && ResolveId(host) is { } mapped
                ? node with { HostId = mapped } : node),
            Detached = board.Detached.ConvertAll(block => block with {
                ParentId = ResolveId(block.ParentId) ?? block.ParentId,
                Placements = [.. block.Placements.Select(p => p with { LayoutId = ResolveId(p.LayoutId) ?? p.LayoutId })]
            }),
            Layout = board.Layout.ToImmutableDictionary(p => RemapBlockId(p.Key), p => p.Value)
        };
    }

    internal (Modifier[] Modifiers, SceneVariable[] Variables) CloneModifierContent(
        ModifierPrefabDocument source, HashSet<Guid> externalRoots) {
        // Populate the entire map first: references may point forward in the variable list.
        var variables = source.Variables.Select(CloneVariable).ToArray();
        var members = source.Modifiers.Select(CloneModifier).ToArray();
        var skip = externalRoots.Count == 0 ? null : externalRoots.Select(id => _idMap[id]).ToHashSet();
        foreach (var variable in variables) RemapReferences(variable, skip);
        foreach (var member in members) RemapReferences(member, skip);
        return (members, variables);
    }

    /// <summary>Rewrites all in-scope ID references and optional file references within <paramref name="root"/>.</summary>
    public void RemapReferences(ModelNode root, HashSet<Guid>? skipDriverSubtrees = null) {
        ArgumentNullException.ThrowIfNull(root);
        ContentGraph.WalkSubtree(root, registry, node => {
            var model = node.Model;
            if (skipDriverSubtrees != null)
                for (ModelNode? current = model; current != null; current = current.ParentNode)
                    if (current is Driver d && skipDriverSubtrees.Contains(d.Id)) return;

            // 1. Remap ReferenceAdapter<T> fields
            IReadOnlyList<ModelField> fields = model is Driver driver
                ? driver.GetFields()
                : node.Registration?.GetFields() ?? [];
            for (int i = 0; i < fields.Count; i++) {
                var field = fields[i];
                if (!field.Type.HasReferences || !field.IsWritable) continue;
                field.RemapIds(model, ResolveId);
                if (FileRemap != null)
                    field.RemapFiles(model, FileRemap);
            }

            // 2. Remap VariableDriver & PrefabElement domain references
            if (model is SceneVariable variable && variable.Value.Constraint != null)
                variable.Value = SnapshotReferences.RemapResource(variable.Value, ResolveId, FileRemap);
            if (model is VariableDriver { VariableId: { } varId } varDriver &&
                ResolveId(varId) is { } nextVarId && nextVarId != varId) {
                varDriver.RemapVariableId(nextVarId);
            } else if (model is IPrefabInstance prefab) {
                if (ResolveId(prefab.PrefabId) is { } nextPrefabId && nextPrefabId != prefab.PrefabId)
                    prefab.PrefabId = nextPrefabId;
                if (!prefab.Overrides.IsEmpty) {
                    bool changed = false;
                    var updated = ImmutableDictionary.CreateBuilder<Guid, ParameterValue>();
                    foreach (var (key, value) in prefab.Overrides) {
                        var nextKey = ResolveId(key) ?? key;
                        var next = SnapshotReferences.Remap(value, ResolveId, FileRemap);
                        changed |= nextKey != key || next != value;
                        updated.Add(nextKey, next);
                    }
                    if (changed) prefab.Overrides = updated.ToImmutable();
                }
            }
        });
    }

    Element CloneElement(Element source, SceneDocument? sourceDocument) {
        var raw = _serializer.WriteElementSnapshot(sourceDocument, source);
        return _serializer.CloneElementInto(TargetDocument ?? sourceDocument, raw, _idMap);
    }

    Modifier CloneModifier(Modifier source) {
        var copy = (Modifier)CloneStandalone(source);
        copy.IsEnabled = source.IsEnabled;
        _idMap[source.Id] = copy.Id;
        return copy;
    }

    OwnedModel CloneOwned(OwnedModel source) {
        var writer = new DriverStateContext(registry);
        var record = writer.WriteChild(source.Owner!, source);
        var reader = new DriverStateContext(registry, idMap: _idMap);
        var copy = reader.ReadChild<OwnedModel>(record);
        return copy;
    }

    SceneVariable CloneVariable(SceneVariable source) {
        var copy = new SceneVariable {
            Id = Guid.NewGuid(),
            Name = source.Name,
            Kind = source.Kind,
            Value = source.Value,
            Unit = source.Unit,
            DisplayScale = source.DisplayScale,
            Min = source.Min,
            Max = source.Max,
            Clamp = source.Clamp,
            IsExposed = source.IsExposed
        };
        _idMap[source.Id] = copy.Id;
        if (source.Drivers.Count > 0) {
            var data = new JsonObject();
            DriverCodec.WriteDrivers(data, source.Drivers, registry);
            new DriverStateContext(registry, idMap: _idMap).ReadDrivers(data, copy);
        }
        return copy;
    }

    ModelNode CloneStandalone(ModelNode source) {
        var entry = ContentGraph.ResolveRegistration(source, registry)
            ?? throw new NotSupportedException($"Unregistered model '{source.GetType().Name}'.");
        var copy = entry is PlacementRegistration placement
            ? placement.Owner.Create().CreatePlacement()!
            : (ModelNode)((IModelFactory)entry).Create();
        var data = new JsonObject();
        var writer = new DriverStateContext(registry);
        var reader = new DriverStateContext(registry, idMap: _idMap);
        var bindings = new JsonObject();
        entry.WriteState(source, data, writer);
        writer.WriteDrivers(bindings, source);
        entry.ReadState(copy, data, reader);
        reader.ReadDrivers(bindings, copy);
        if (source is Arrangement layout)
            _idMap[layout.Id] = ((Arrangement)copy).Id;
        return copy;
    }

    string RemapParameterTarget(string target) {
        // Format: "element:<guid>/..." or "variable:<guid>" etc.
        var parts = target.Split('/');
        for (int i = 0; i < parts.Length; i++) {
            int colon = parts[i].LastIndexOf(':');
            if (colon >= 0 && Guid.TryParse(parts[i].AsSpan(colon + 1), out var oldId) && ResolveId(oldId) is { } nextId)
                parts[i] = $"{parts[i][..(colon + 1)]}{nextId:D}";
        }
        return string.Join('/', parts);
    }
}
