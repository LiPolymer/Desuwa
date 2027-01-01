using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal static class AuthoringValidation {
    internal static void Verify(SceneDocument document, PluginRegistry registry, IPrefabResolver? prefabs,
        Func<AssetId, bool> exists, SceneDocument? original = null) {
        if (document.MissingTypes.Count > 0) throw new InvalidDataException(string.Join(", ", document.MissingTypes));
        var variables = document.Variables.Select(v => v.Id).ToHashSet();
        var outputs = document.Board.Outputs.ToDictionary(v => v.Id, v => v.Kind);
        // A live scene may already use external files. Never grant the peer new paths.
        HashSet<FileReference.External>? files = null;
        if (original != null) ContentGraph.VisitReferences(original, registry, hit => {
            if (hit.Reference.File is FileReference.External file) (files ??= []).Add(file);
        });
        ContentGraph.VisitReferences(document, registry, hit => {
            var r = hit.Reference;
            if (r.File is FileReference.External file && files?.Contains(file) != true)
                throw new InvalidDataException("Import external files into the asset library first.");
            if (r.AssetId is { } asset && !exists(asset)) throw new InvalidDataException($"Unknown asset {asset}");
            if (r.Kind == ReferenceKind.Variable && r.TargetId is { } id && !variables.Contains(id))
                throw new InvalidDataException($"Unknown variable {id}");
            if (r.Kind == ReferenceKind.Port && r.TargetId is { } output) {
                if (!outputs.TryGetValue(output, out var kind)) throw new InvalidDataException($"Unknown output {output}");
                if (hit.Owner is VariableDriver wire && wire.PortKind != kind)
                    throw new InvalidDataException($"Incompatible output type {output}");
            }
            if (r.Kind == ReferenceKind.Prefab && r.TargetId is { } prefab && prefabs?.Describe(prefab) == null && registry.FindPrefab(prefab) == null)
                throw new InvalidDataException($"Unknown prefab {prefab}");
        });
        ContentGraph.Walk(document, registry, node => {
            if (node.Model is MissingDriver driver) throw new InvalidDataException($"Unknown driver {driver.SourceId}");
            if (node.Model is Modifier { Owner: { } owner } m && ModifierPrefabs.Issue(owner, m, registry, prefabs) is { } issue)
                throw new InvalidDataException(issue);
        });
        BlockSelection.ValidateHosts(document, registry);
        // A detached target is dormant, but its saved exposure must survive until reattachment.
        if (document.Parameters.Count == 0) return;
        var resolved = ParameterCatalog.ResolveDefinitions(registry, document.Parameters, document.Variables,
            document.Root, [], document.Board.Detached).Select(p => p.Id).ToHashSet();
        if (document.Parameters.Any(p => !resolved.Contains(p.Id))) throw new InvalidDataException("Dangling exposed parameter.");
    }
}
