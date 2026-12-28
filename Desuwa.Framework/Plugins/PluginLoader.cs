using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Desuwa.Framework.Plugins;

internal enum PluginLoadStatus {
    Loaded,
    Disabled,
    Incompatible,
    Failed,
    Conflict,
    Shadowed,
    SafeMode
}

internal sealed record PluginLoadResult(
    string PluginId,
    PluginLoadStatus Status,
    PluginManifest? Manifest = null,
    string? Error = null,
    Exception? Exception = null,
    bool IsBuiltIn = false,
    string? PluginDirectory = null,
    bool IsDevOverride = false) {
    /// <summary>Actual entry type of a successfully registered plugin. Inspection never loads candidate assemblies.</summary>
    public Type? EntryType { get; init; }
}

internal sealed partial class PluginLoader {
    readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
    readonly List<PluginLoadResult> _results = [];
    readonly string _pluginDataRoot;
    readonly ILoggerFactory _loggerFactory;
    readonly ILogger _log;

    public PluginLoader(string? pluginDataRoot = null, ILoggerFactory? loggerFactory = null) {
        _pluginDataRoot = string.IsNullOrWhiteSpace(pluginDataRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Desuwa", "plugin-data")
            : Path.GetFullPath(pluginDataRoot);
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _log = _loggerFactory.CreateLogger("PluginLoader");
    }

    public PluginRegistry Registry { get; } = new();
    public ILoggerFactory LoggerFactory => _loggerFactory;
    public IReadOnlyList<PluginLoadResult> Results => _results;
    public IReadOnlyCollection<string> LoadedPluginIds => _loaded;
    public bool IsLoaded(string pluginId) => _loaded.Contains(pluginId);

    /// <summary>Loads a trusted/built-in plugin and throws on any registration error.</summary>
    public void Load(IPlugin plugin, PluginManifest? manifest = null) {
        ArgumentNullException.ThrowIfNull(plugin);
        manifest ??= PluginManifest.ForBuiltIn(plugin.Id);
        var result = TryLoad(plugin, manifest, pluginDirectory: null, isBuiltIn: true);
        if (result.Status != PluginLoadStatus.Loaded)
            throw result.Exception ?? new InvalidOperationException(result.Error ?? $"Failed to load plugin '{plugin.Id}'.");
    }

    /// <summary>
    /// Attempts to load a plugin with API version validation, dependency checks, and transactional error isolation.
    /// Never throws for plugin-side failures; records and returns a <see cref="PluginLoadResult"/>.
    /// </summary>
    public PluginLoadResult TryLoad(
        IPlugin plugin,
        PluginManifest? manifest = null,
        string? pluginDirectory = null,
        bool isBuiltIn = false,
        bool isDevOverride = false) {
        ArgumentNullException.ThrowIfNull(plugin);
        string id = manifest?.Id ?? plugin.GetType().FullName ?? plugin.GetType().Name;
        try {
            string actual = plugin.Id;
            PluginManifest.ValidatePluginId(actual, nameof(plugin));
            if (manifest != null && actual != id)
                throw new InvalidOperationException($"Manifest ID '{id}' does not match plugin ID '{actual}'.");
            id = actual;
        } catch (Exception ex) {
            return AddResult(new(id, PluginLoadStatus.Failed, manifest, ex.Message, ex, isBuiltIn, pluginDirectory, isDevOverride));
        }

        if (_loaded.Contains(id)) {
            var ex = new InvalidOperationException($"Plugin '{id}' is already loaded.");
            return AddResult(new(id, PluginLoadStatus.Failed, manifest, ex.Message, ex, isBuiltIn, pluginDirectory, isDevOverride));
        }

        if (manifest != null) {
            try {
                manifest.Validate();
            } catch (Exception ex) {
                return AddResult(new(id, PluginLoadStatus.Failed, manifest, ex.Message, ex, isBuiltIn, pluginDirectory, isDevOverride));
            }


            if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason))
                return AddResult(new(id, PluginLoadStatus.Incompatible, manifest, reason, null, isBuiltIn, pluginDirectory, isDevOverride));

            foreach (var dep in manifest.Dependencies) {
                if (!_loaded.Contains(dep)) {
                    var msg = $"Plugin '{id}' requires unloaded dependency '{dep}'.";
                    return AddResult(new(id, PluginLoadStatus.Failed, manifest, msg, null, isBuiltIn, pluginDirectory, isDevOverride));
                }
            }
        }

        try {
            var data = Path.GetFullPath(Path.Combine(_pluginDataRoot, id));
            if (Path.GetDirectoryName(data) != Path.TrimEndingDirectorySeparator(_pluginDataRoot) ||
                Directory.Exists(data) && File.GetAttributes(data).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Invalid plugin data directory.");
            var env = new PluginEnvironment(
                id,
                data,
                manifest,
                pluginDirectory,
                isBuiltIn,
                _loggerFactory);
            var builder = new PluginBuilder(id, env);
            plugin.Register(builder);
            Registry.Register(builder);
            _loaded.Add(id);
            return AddResult(new(id, PluginLoadStatus.Loaded, manifest, IsBuiltIn: isBuiltIn,
                PluginDirectory: pluginDirectory, IsDevOverride: isDevOverride) { EntryType = plugin.GetType() });
        } catch (Exception ex) {
            return AddResult(new(id, PluginLoadStatus.Failed, manifest, ex.Message, ex, isBuiltIn, pluginDirectory, isDevOverride));
        }
    }

    /// <summary>Records an external discovery outcome (e.g., disabled, malformed manifest, or assembly load failure).</summary>
    public PluginLoadResult RecordResult(PluginLoadResult result) {
        ArgumentNullException.ThrowIfNull(result);
        return AddResult(result);
    }

    /// <summary>
    /// Orders discovered plugin manifests topologically by <see cref="PluginManifest.Dependencies"/>.
    /// Reports manifests with missing dependencies or dependency cycles in <paramref name="unresolved"/>.
    /// </summary>
    public static IReadOnlyList<PluginManifest> OrderByDependencies(
        IReadOnlyList<PluginManifest> manifests,
        IReadOnlySet<string> alreadyLoaded,
        out IReadOnlyList<(PluginManifest Manifest, string Reason)> unresolved) {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(alreadyLoaded);

        var byId = new Dictionary<string, PluginManifest>(StringComparer.Ordinal);
        var bad = new List<(PluginManifest Manifest, string Reason)>();
        var candidates = new List<PluginManifest>(manifests.Count);

        foreach (var m in manifests) {
            if (!byId.TryAdd(m.Id, m)) {
                bad.Add((m, $"Duplicate plugin manifest ID '{m.Id}'."));
                continue;
            }
            candidates.Add(m);
        }

        var remaining = new Dictionary<string, PluginManifest>(byId, StringComparer.Ordinal);
        var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // First drop anything whose dependency does not exist at all (neither loaded nor discovered).
        bool pruned;
        do {
            pruned = false;
            foreach (var m in remaining.Values.ToArray()) {
                foreach (var dep in m.Dependencies) {
                    if (!alreadyLoaded.Contains(dep) && !remaining.ContainsKey(dep)) {
                        remaining.Remove(m.Id);
                        bad.Add((m, $"Missing dependency '{dep}'."));
                        pruned = true;
                        break;
                    }
                }
            }
        } while (pruned);

        foreach (var m in remaining.Values) {
            int deg = 0;
            foreach (var dep in m.Dependencies) {
                if (alreadyLoaded.Contains(dep))
                    continue;
                deg++;
                if (!dependents.TryGetValue(dep, out var list)) {
                    list = [];
                    dependents[dep] = list;
                }
                list.Add(m.Id);
            }
            inDegree[m.Id] = deg;
        }

        var ready = new Queue<string>(candidates
            .Where(m => remaining.ContainsKey(m.Id) && inDegree[m.Id] == 0)
            .Select(m => m.Id));

        var ordered = new List<PluginManifest>(remaining.Count);
        while (ready.Count > 0) {
            var id = ready.Dequeue();
            ordered.Add(remaining[id]);
            if (dependents.TryGetValue(id, out var nextList)) {
                foreach (var next in nextList) {
                    if (--inDegree[next] == 0)
                        ready.Enqueue(next);
                }
            }
        }

        if (ordered.Count < remaining.Count) {
            var orderedIds = ordered.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var m in candidates) {
                if (remaining.ContainsKey(m.Id) && !orderedIds.Contains(m.Id))
                    bad.Add((m, "Circular plugin dependency detected."));
            }
        }

        unresolved = bad;
        return ordered;
    }

    PluginLoadResult AddResult(PluginLoadResult result) {
        _results.Add(result);
        switch (result.Status) {
            case PluginLoadStatus.Loaded:
                var kind = result.IsDevOverride ? " (dev override)" : result.IsBuiltIn ? " (built-in)" : string.Empty;
                _log.LogInformation("Loaded plugin '{PluginId}' v{Version}{Kind}",
                    result.PluginId, result.Manifest?.Version ?? "?", kind);
                break;
            case PluginLoadStatus.Disabled:
            case PluginLoadStatus.Shadowed:
            case PluginLoadStatus.SafeMode:
                _log.LogInformation("Skipped plugin '{PluginId}' ({Status}).", result.PluginId, result.Status);
                break;
            case PluginLoadStatus.Incompatible:
            case PluginLoadStatus.Conflict:
                _log.LogWarning("Rejected plugin '{PluginId}' ({Status}): {Error}",
                    result.PluginId, result.Status, result.Error);
                break;
            default:
                _log.LogError(result.Exception, "Failed to load plugin '{PluginId}': {Error}",
                    result.PluginId, result.Error);
                break;
        }
        return result;
    }
}
