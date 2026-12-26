using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Prefabs;

public enum PrefabKind {
    Element,
    Modifier
}

public enum PrefabSource {
    None,
    SceneBundle,
    GlobalLibrary,
    Plugin
}

public abstract record PrefabDocument(Guid Id, string Name, string? Description, DateTimeOffset? UpdatedAt) {
    public abstract PrefabKind Kind { get; }
    public abstract IReadOnlyList<ExposedParameter> ResolveParameters(PluginRegistry registry);
}

public sealed record ElementPrefabDocument(Guid Id, string Name, SceneDocument Content,
    string? Description = null, DateTimeOffset? UpdatedAt = null)
    : PrefabDocument(Id, Name, Description, UpdatedAt) {
    public override PrefabKind Kind => PrefabKind.Element;
    public override IReadOnlyList<ExposedParameter> ResolveParameters(PluginRegistry registry) =>
        ParameterCatalog.Resolve(Content, registry);
}

public sealed record PrefabEntryInfo(
    Guid Id,
    string Name,
    PrefabKind Kind,
    PrefabSource Source,
    string? Description = null,
    DateTimeOffset? UpdatedAt = null,
    string? PluginKey = null) {
    public bool IsReadOnly => Source is not (PrefabSource.SceneBundle or PrefabSource.GlobalLibrary);
}

public interface IPrefabResolver {
    PrefabDocument? Resolve(Guid id);
    PrefabEntryInfo? Describe(Guid id);
    event Action<Guid>? PrefabChanged;
}

/// <summary>
/// Tracks the active prefab nesting stack on an element context to prevent infinite recursion.
/// </summary>
public sealed class PrefabStackGuard {
    public const int MaxDepth = 8;

    readonly Guid[] _chain;

    public int Depth => _chain.Length;

    public PrefabStackGuard() => _chain = [];

    PrefabStackGuard(Guid[] chain) => _chain = chain;

    public bool Contains(Guid prefabId) => _chain.Contains(prefabId);

    public bool CanEnter(Guid prefabId) => Depth < MaxDepth && !Contains(prefabId);

    public PrefabStackGuard Enter(Guid prefabId) {
        var next = new Guid[_chain.Length + 1];
        _chain.CopyTo(next, 0);
        next[^1] = prefabId;
        return new PrefabStackGuard(next);
    }
}

/// <summary>
/// Serializes and deserializes <see cref="PrefabDocument"/> files (<c>.prefab.json</c>).
/// </summary>
public sealed class PrefabSerializer(PluginRegistry registry) {
    public const string FormatId = "desuwa.prefab";
    public const int CurrentFormatVersion = 1;
    public const string FileExtension = ".prefab.json";

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 256 };
    readonly SceneSerializer _sceneSerializer = new(registry);

    public byte[] Serialize(PrefabDocument document) {
        ArgumentNullException.ThrowIfNull(document);
        var contentNode = document switch {
            ElementPrefabDocument element => _sceneSerializer.WriteDocument(element.Content),
            ModifierPrefabDocument stack => WriteStack(stack),
            _ => throw new JsonException($"Unsupported prefab kind '{document.Kind}'.")
        };

        var root = new JsonObject {
            ["format"] = FormatId,
            ["formatVersion"] = CurrentFormatVersion,
            ["kind"] = KindName(document.Kind),
            ["id"] = document.Id,
            ["name"] = document.Name,
            ["sceneSchemaVersion"] = SceneSerializer.CurrentVersion,
            ["content"] = contentNode
        };
        if (!string.IsNullOrWhiteSpace(document.Description))
            root["description"] = document.Description.Trim();
        if (document.UpdatedAt is { } updatedAt)
            root["updatedAt"] = updatedAt;

        return JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
    }

    JsonObject WriteStack(ModifierPrefabDocument stack) {
        ModifierPrefabs.Validate(stack.Modifiers, registry);
        var data = new JsonObject {
            ["schemaVersion"] = SceneSerializer.CurrentVersion,
            ["modifiers"] = _sceneSerializer.WriteModifiers(stack.Modifiers, new DriverStateContext(registry), stack.Extensions)
        };
        ParameterCatalog.Write(stack.Parameters, data);
        return data;
    }

    public PrefabDocument Deserialize(ReadOnlyMemory<byte> utf8) {
        var root = JsonNode.Parse(utf8.Span, documentOptions: new JsonDocumentOptions {
            MaxDepth = 256, AllowDuplicateProperties = false
        }) as JsonObject ?? throw new JsonException("Invalid prefab document.");

        var format = RequiredString(root, "format");
        if (format != FormatId)
            throw new JsonException($"Invalid prefab format '{format}'.");
        var version = root["formatVersion"]?.GetValue<int>()
            ?? throw new JsonException("Prefab is missing formatVersion.");
        if (version != CurrentFormatVersion)
            throw new JsonException($"Unsupported prefab format version '{version}'.");

        var kind = ParseKind(RequiredString(root, "kind"));
        var id = root["id"] is JsonValue idVal && idVal.TryGetValue<string>(out var idText) && Guid.TryParse(idText, out var parsed) && parsed != Guid.Empty
            ? parsed
            : throw new JsonException("Invalid prefab ID.");
        var name = RequiredString(root, "name");
        var description = root["description"] is JsonValue descVal && descVal.TryGetValue<string>(out var descText)
            ? descText : null;
        DateTimeOffset? updatedAt = root["updatedAt"] is JsonValue updVal && updVal.TryGetValue<DateTimeOffset>(out var dto)
            ? dto : null;

        if (root["content"] is not JsonObject contentNode)
            throw new JsonException("Prefab is missing content.");

        if (kind == PrefabKind.Modifier) {
            if (SceneJson.Take<int>(contentNode, "schemaVersion") != SceneSerializer.CurrentVersion)
                throw new JsonException("Unsupported modifier prefab schema.");
            var extensions = new System.Runtime.CompilerServices.ConditionalWeakTable<object, JsonObject>();
            var models = _sceneSerializer.ReadModifiers(SceneJson.ArrayField(contentNode, "modifiers"), extensions);
            if (models.Length == 0 || models.Any(m => m is PrefabModifier))
                throw new JsonException("Invalid or nested modifier prefab.");
            return new ModifierPrefabDocument(id, name, models, ParameterCatalog.Read(contentNode), description, updatedAt) {
                Extensions = extensions
            };
        }
        return new ElementPrefabDocument(id, name, _sceneSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(contentNode, JsonOptions)), description, updatedAt);
    }

    public static string KindName(PrefabKind kind) => kind switch {
        PrefabKind.Element => "element",
        PrefabKind.Modifier => "modifier",
        _ => throw new JsonException($"Unknown prefab kind '{kind}'.")
    };

    public static PrefabKind ParseKind(string name) => name switch {
        "element" => PrefabKind.Element,
        "modifier" => PrefabKind.Modifier,
        _ => throw new JsonException($"Unknown prefab kind '{name}'.")
    };

    static string RequiredString(JsonObject obj, string key) =>
        obj[key] is JsonValue val && val.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new JsonException($"Prefab is missing '{key}'.");

    /// <summary>
    /// Extracts a subtree from an existing scene document together with all transitively referenced
    /// scene variables (and their driver DAG dependencies), cloning into a standalone <see cref="SceneDocument"/>.
    /// </summary>
    public SceneDocument ExtractContainerDocument(SceneDocument sourceDocument, IContainer container) {
        ArgumentNullException.ThrowIfNull(sourceDocument);
        ArgumentNullException.ThrowIfNull(container);

        var sourceElement = (Element)container;
        var rootBytes = _sceneSerializer.SerializeElementSubtree(sourceDocument, sourceElement, out var referencedVarIds);

        // Expand transitive variable dependencies (DAG) from sourceDocument.Variables.
        var varById = sourceDocument.Variables.ToDictionary(v => v.Id);
        var neededIds = new HashSet<Guid>();
        var queue = new Queue<Guid>(referencedVarIds);
        while (queue.Count > 0) {
            var varId = queue.Dequeue();
            if (!neededIds.Add(varId) || !varById.TryGetValue(varId, out var variable))
                continue;
            foreach (var driver in DriverTree.Walk(variable.Drivers)) {
                if (driver is VariableDriver && driver.VariableId is { } depId && !neededIds.Contains(depId))
                    queue.Enqueue(depId);
            }
        }

        // Assemble a standalone SceneDocument JSON with the extracted container as root + extracted variables.
        var rootNode = JsonNode.Parse(rootBytes) as JsonObject
            ?? throw new JsonException("Failed to extract element subtree.");
        var sceneJson = new JsonObject {
            ["schemaVersion"] = SceneSerializer.CurrentVersion,
            ["id"] = Guid.NewGuid(),
            ["root"] = rootNode
        };

        var extractedVars = sourceDocument.Variables.Where(v => neededIds.Contains(v.Id)).ToArray();
        if (extractedVars.Length > 0) {
            var varsArray = new JsonArray();
            var context = new DriverStateContext(registry);
            foreach (var v in extractedVars) {
                var vObj = new JsonObject {
                    ["id"] = v.Id,
                    ["name"] = v.Name,
                    ["kind"] = DriverCodec.GetKindName(v.Kind),
                    ["value"] = DriverCodec.EncodeValue(v.Value, v.Kind)
                };
                if (!string.IsNullOrEmpty(v.Unit))
                    vObj["unit"] = v.Unit;
                if (v.Kind is DriverValueKind.Number or DriverValueKind.Vector2) {
                    if (v.DisplayScale != 1)
                        vObj["displayScale"] = v.DisplayScale;
                    vObj["min"] = v.Min;
                    vObj["max"] = v.Max;
                    if (v.Clamp)
                        vObj["clamp"] = true;
                }
                if (v.IsExposed)
                    vObj["exposed"] = true;
                context.BeginOwner(v.Id);
                context.WriteDrivers(vObj, v);
                varsArray.Add(vObj);
            }
            sceneJson["variables"] = varsArray;
        }

        var extracted = _sceneSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(sceneJson));
        if (sourceDocument.Parameters.Count > 0) {
            var targets = ParameterCatalog.Candidates(extracted, registry).Select(p => p.Target).ToHashSet(StringComparer.Ordinal);
            extracted.Parameters = sourceDocument.Parameters.FindAll(p => targets.Contains(p.Target));
        }
        return extracted;
    }

    /// <summary>
    /// Instantiates a fresh copy of a prefab's content into <paramref name="targetDocument"/> for unpacking,
    /// baking <paramref name="overrides"/> into cloned local variables, migrating external instance
    /// <paramref name="instanceDrivers"/> so they run before internal drivers, and remapping all IDs.
    /// </summary>
    public (Element Element, List<SceneVariable> AddedVariables) UnpackInto(
        ElementPrefabDocument prefab,
        IReadOnlyDictionary<Guid, ParameterValue> overrides,
        SceneDocument targetDocument,
        DriverStackCollection? instanceDrivers = null) {
        // Bake into an isolated copy before cloning IDs. External variable references
        // belong to the parent even when extraction retained the same local GUID.
        var content = prefab.Content;
        HashSet<Guid> externalRoots = [];
        if (instanceDrivers is { Count: > 0 } || overrides.Count > 0) {
            content = _sceneSerializer.Deserialize(_sceneSerializer.Serialize(content));
            var targets = ParameterCatalog.Resolve(content, registry).ToDictionary(p => p.Id);
            const string stale = "实例有失效的覆盖或驱动栈。请先恢复对应的公开参数，或在检查器中清理失效配置。";
            foreach (var (id, value) in overrides) {
                if (!targets.TryGetValue(id, out var parameter) || !parameter.Accepts(value))
                    throw new InvalidOperationException(stale);
                parameter.Apply(value);
            }
            if (instanceDrivers != null) {
                foreach (var (slot, stack) in instanceDrivers) {
                    if (!PrefabParameters.TryParseVariableId(slot, out var id) ||
                        !targets.TryGetValue(id, out var parameter) || !parameter.Drivable)
                        throw new InvalidOperationException(stale);
                    foreach (var driver in DriverTree.Walk(stack.Operations))
                        if (registry.FindDriver(driver.SourceId)?.Scope == DriverSourceScope.Host)
                            throw new InvalidOperationException($"「{parameter.Name}」的驱动器依赖组件宿主，无法迁移。请先移除或替换该驱动器。");
                    var copied = DriverTree.Copy(stack.Operations, registry);
                    foreach (var op in copied) externalRoots.Add(op.Id);
                    var target = parameter.Source.Stack;
                    target.Operations = copied.AddRange(target.Operations);
                }
            }
        }

        var addedVariables = new List<SceneVariable>();
        var varIdRemap = new Dictionary<Guid, Guid>();
        var usedNames = targetDocument.Variables.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Clone prefab variables with fresh IDs and baked overrides.
        var varSources = new List<(SceneVariable Clone, SceneVariable Source)>();
        foreach (var src in content.Variables) {
            var newId = Guid.NewGuid();
            varIdRemap[src.Id] = newId;
            var baseName = string.IsNullOrWhiteSpace(src.Name) ? "变量" : src.Name;
            var candidate = usedNames.Contains(baseName) ? $"{prefab.Name}/{baseName}" : baseName;
            var unique = candidate;
            for (int i = 2; usedNames.Contains(unique); i++)
                unique = $"{candidate} {i}";
            usedNames.Add(unique);

            var clone = new SceneVariable {
                Id = newId,
                Name = unique,
                Kind = src.Kind,
                Value = src.Value,
                Unit = src.Unit,
                DisplayScale = src.DisplayScale,
                Min = src.Min,
                Max = src.Max,
                Clamp = src.Clamp,
                IsExposed = src.IsExposed
            };
            varSources.Add((clone, src));
            addedVariables.Add(clone);
        }

        // Remap variable references inside cloned variable driver stacks and the root element.
        var prefabBytes = _sceneSerializer.Serialize(content);
        var prefabJson = JsonNode.Parse(prefabBytes) as JsonObject
            ?? throw new JsonException("Failed to serialize prefab content for unpack.");
        RemapVariableIds(prefabJson["root"], varIdRemap, externalRoots);

        var driverIds = new HashSet<Guid>();
        foreach (var (clone, src) in varSources) {
            if (src.Drivers.Count == 0)
                continue;
            var tempCtx = new DriverStateContext(registry);
            var tempObj = new JsonObject();
            tempCtx.BeginOwner(clone.Id);
            tempCtx.WriteDrivers(tempObj, src);
            if (tempObj.ContainsKey("drivers")) {
                RemapVariableIds(tempObj["drivers"], varIdRemap, externalRoots);
                DriverCodec.ReadDrivers(tempObj, clone.Drivers, registry, driverIds, clone: true);
            }
        }

        var rootNode = prefabJson["root"] as JsonObject
            ?? throw new JsonException("Prefab content is missing root element.");
        var element = _sceneSerializer.CloneElementInto(targetDocument, rootNode);
        return (element, addedVariables);
    }

    static void RemapVariableIds(JsonNode? node, Dictionary<Guid, Guid> remap, HashSet<Guid> externalRoots) {
        if (remap.Count == 0 || node == null)
            return;
        if (node is JsonArray array) {
            foreach (var item in array)
                RemapVariableIds(item, remap, externalRoots);
            return;
        }
        if (node is not JsonObject obj)
            return;
        if (externalRoots.Count != 0 && obj["id"] is JsonValue key && key.TryGetValue<Guid>(out var id) && externalRoots.Contains(id))
            return;
        if (obj["operation"] is JsonValue op && op.TryGetValue<string>(out var opId) &&
            opId == DriverSources.Variable &&
            obj["variableId"] is JsonValue idVal && idVal.TryGetValue<string>(out var idText) &&
            Guid.TryParse(idText, out var oldId) && remap.TryGetValue(oldId, out var newId)) {
            obj["variableId"] = newId.ToString("D");
        }
        foreach (var pair in obj)
            RemapVariableIds(pair.Value, remap, externalRoots);
    }
}
