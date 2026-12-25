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
            Driver driver => DriverCodec.Clone(driver, registry),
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
        var copy = _serializer.Deserialize(_serializer.Serialize(source));
        // Regenerate all identities while keeping internal references coherent.
        var fresh = new SceneDocument(CloneElement(copy.Root, copy));
        var varCopies = new List<SceneVariable>(copy.Variables.Count);
        foreach (var v in copy.Variables) {
            var clonedVar = CloneVariable(v);
            varCopies.Add(clonedVar);
            fresh.Variables.Add(clonedVar);
        }
        foreach (var v in varCopies)
            RemapReferences(v);
        RemapReferences(fresh.Root);
        if (copy.Parameters.Count > 0) {
            var validTargets = ParameterCatalog.Candidates(fresh, registry).Select(c => c.Target).ToHashSet(StringComparer.Ordinal);
            var builder = ImmutableList.CreateBuilder<ParameterDefinition>();
            foreach (var p in copy.Parameters) {
                var remappedTarget = RemapParameterTarget(p.Target);
                if (validTargets.Contains(remappedTarget)) {
                    var nextId = ResolveId(p.Id) ?? p.Id;
                    builder.Add(p with { Id = nextId, Target = remappedTarget });
                }
            }
            fresh.Parameters = builder.ToImmutable();
        }
        return fresh;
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

        var needed = new HashSet<Guid>();
        var queue = new Queue<Guid>(ContentGraph.CollectVariableIds(root, registry));
        var varById = sourceDocument.Variables.ToDictionary(v => v.Id);
        while (queue.Count > 0) {
            var id = queue.Dequeue();
            if (!needed.Add(id) || !varById.TryGetValue(id, out var variable))
                continue;
            foreach (var dep in ContentGraph.CollectVariableIds(variable, registry)) {
                if (!needed.Contains(dep))
                    queue.Enqueue(dep);
            }
        }

        var clonedVars = new List<SceneVariable>(needed.Count);
        foreach (var v in sourceDocument.Variables) {
            if (!needed.Contains(v.Id)) continue;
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

    /// <summary>Rewrites all in-scope ID references and optional file references within <paramref name="root"/>.</summary>
    public void RemapReferences(ModelNode root, HashSet<Guid>? skipDriverSubtrees = null) {
        ArgumentNullException.ThrowIfNull(root);
        ContentGraph.WalkSubtree(root, registry, node => {
            var model = node.Model;
            if (skipDriverSubtrees != null && model is Driver d && skipDriverSubtrees.Contains(d.Id))
                return;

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

            // 2. Remap legacy FileSlot bindings when FileRemap is supplied
            if (FileRemap != null && node.Registration?.References is { } refs) {
                foreach (var binding in refs) {
                    if (binding is FileSlotBinding fileSlot) {
                        var current = fileSlot.Get(model);
                        var next = FileRemap(current);
                        if (next != current)
                            fileSlot.Set(model, next);
                    }
                }
            }

            // 3. Remap VariableDriver & PrefabElement domain references
            if (model is VariableDriver { VariableId: { } varId } varDriver &&
                ResolveId(varId) is { } nextVarId && nextVarId != varId) {
                if (skipDriverSubtrees == null || !IsInsideSkippedDriver(varDriver, skipDriverSubtrees))
                    varDriver.RemapVariableId(nextVarId);
            } else if (model is PrefabElement prefab) {
                if (ResolveId(prefab.PrefabId) is { } nextPrefabId && nextPrefabId != prefab.PrefabId)
                    prefab.PrefabId = nextPrefabId;
                if (!prefab.Overrides.IsEmpty) {
                    ImmutableDictionary<Guid, ParameterValue>.Builder? updated = null;
                    foreach (var (key, value) in prefab.Overrides) {
                        if (ResolveId(key) is { } nextKey && nextKey != key) {
                            updated ??= ImmutableDictionary.CreateBuilder<Guid, ParameterValue>();
                            updated[nextKey] = value;
                        } else if (updated != null) {
                            updated[key] = value;
                        }
                    }
                    if (updated != null) {
                        foreach (var (key, value) in prefab.Overrides)
                            if (ResolveId(key) == null && !updated.ContainsKey(key))
                                updated[key] = value;
                        prefab.Overrides = updated.ToImmutable();
                    }
                }
            }
        });
    }

    static bool IsInsideSkippedDriver(Driver driver, HashSet<Guid> skipped) {
        for (Driver? cur = driver; cur != null; cur = cur.Parent?.Owner?.Operation) {
            if (skipped.Contains(cur.Id))
                return true;
        }
        return false;
    }

    Element CloneElement(Element source, SceneDocument? sourceDocument) {
        var raw = _serializer.WriteElementSnapshot(sourceDocument, source);
        return _serializer.CloneElementInto(TargetDocument ?? sourceDocument, raw, _idMap);
    }

    Modifier CloneModifier(Modifier source) {
        var copy = registry.Duplicate(source);
        _idMap[source.Id] = copy.Id;
        return copy;
    }

    OwnedModel CloneOwned(OwnedModel source) {
        var writer = new DriverStateContext(registry);
        var record = writer.WriteChild(source.Owner!, source);
        var reader = new DriverStateContext(registry, [], clone: true);
        var copy = reader.ReadChild<OwnedModel>(record);
        if (source.Id is { } oldId && copy.Id is { } newId)
            _idMap[oldId] = newId;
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
        if (source.Drivers.Count > 0)
            DriverTree.Copy(source.Drivers, copy.Drivers, registry);
        return copy;
    }

    ModelNode CloneStandalone(ModelNode source) {
        var entry = (IModelFactory)registry[source.GetType()];
        var copy = (ModelNode)entry.Create();
        var data = new JsonObject();
        var writer = new DriverStateContext(registry);
        var reader = new DriverStateContext(registry, [], clone: true);
        var bindings = new JsonObject();
        registry[source.GetType()].WriteState(source, data, writer);
        writer.WriteDrivers(bindings, source);
        registry[source.GetType()].ReadState(copy, data, reader);
        reader.ReadDrivers(bindings, copy);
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
