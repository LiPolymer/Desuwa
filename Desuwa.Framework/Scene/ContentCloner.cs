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

        var variables = ContentGraph.VariableClosure([root], sourceDocument, registry);
        var clonedVars = new List<SceneVariable>(variables.Length);
        foreach (var v in variables) {
            var clone = CloneVariable(v);
            if (renameVariable != null)
                clone.Name = renameVariable(v);
            clonedVars.Add(clone);
        }

        var clonedRoot = CloneElement(root, sourceDocument);
        foreach (var v in clonedVars)
            RemapReferences(v);
        RemapReferences(clonedRoot);
        return (clonedRoot, clonedVars);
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
            if (model is SceneVariable variable && variable.Value.ResourceType != null)
                variable.Value = SnapshotReferences.RemapResource(variable.Value, ResolveId, FileRemap);
            if (model is VariableDriver { VariableId: { } varId } varDriver &&
                ResolveId(varId) is { } nextVarId && nextVarId != varId) {
                varDriver.RemapVariableId(nextVarId);
            } else if (model is IPrefabInstance prefab) {
                if (ResolveId(prefab.PrefabId) is { } nextPrefabId && nextPrefabId != prefab.PrefabId)
                    prefab.PrefabId = nextPrefabId;
                if (!prefab.Overrides.IsEmpty) {
                    ImmutableDictionary<Guid, ParameterValue>.Builder? updated = null;
                    foreach (var (key, value) in prefab.Overrides) {
                        var nextKey = ResolveId(key) ?? key;
                        var next = SnapshotReferences.Remap(value, ResolveId, FileRemap);
                        if (nextKey == key && next == value) continue;
                        updated ??= prefab.Overrides.ToBuilder();
                        updated.Remove(key);
                        updated.Add(nextKey, next);
                    }
                    if (updated != null) prefab.Overrides = updated.ToImmutable();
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
