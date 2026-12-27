using System.Reflection;

namespace Desuwa.Framework.Plugins;

public sealed partial class PluginLoader {
    /// <summary>
    /// Discovers and loads external plugins from subdirectories of <paramref name="pluginsDirectory"/>,
    /// each containing a <c>plugin.json</c> manifest. Failures are isolated per plugin and recorded in <see cref="Results"/>.
    /// </summary>
    public IReadOnlyList<PluginLoadResult> LoadFromDirectory(
        string pluginsDirectory,
        IReadOnlySet<string>? disabledPluginIds = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsDirectory);
        if (!Directory.Exists(pluginsDirectory))
            return [];

        var batchResults = new List<PluginLoadResult>();
        var candidates = new List<PluginManifest>();
        var dirById = new Dictionary<string, string>(StringComparer.Ordinal);

        string[] subdirs;
        try {
            subdirs = Directory.GetDirectories(pluginsDirectory);
            Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
        } catch (Exception ex) {
            batchResults.Add(RecordResult(new(Path.GetFileName(pluginsDirectory), PluginLoadStatus.Failed, Error: ex.Message, Exception: ex)));
            return batchResults;
        }

        foreach (var dir in subdirs) {
            var manifestPath = Path.Combine(dir, PluginManifest.FileName);
            if (!File.Exists(manifestPath))
                continue;

            PluginManifest manifest;
            try {
                manifest = PluginManifest.LoadFromFile(manifestPath);
            } catch (Exception ex) {
                var fallbackId = Path.GetFileName(dir);
                batchResults.Add(RecordResult(new(fallbackId, PluginLoadStatus.Failed, Error: $"Invalid {PluginManifest.FileName}: {ex.Message}", Exception: ex)));
                continue;
            }

            if (disabledPluginIds != null && disabledPluginIds.Contains(manifest.Id)) {
                batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Disabled, manifest)));
                continue;
            }

            if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason)) {
                batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Incompatible, manifest, reason)));
                continue;
            }

            candidates.Add(manifest);
            dirById.TryAdd(manifest.Id, dir);
        }

        var ordered = OrderByDependencies(candidates, _loaded, out var unresolved);
        foreach (var (manifest, reason) in unresolved)
            batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Failed, manifest, reason)));

        foreach (var manifest in ordered) {
            var dir = dirById[manifest.Id];
            batchResults.Add(TryLoadFromFolder(dir, manifest));
        }

        return batchResults;
    }

    /// <summary>
    /// Loads a single external plugin from <paramref name="pluginDirectory"/> using its <c>plugin.json</c> manifest
    /// and an isolated <see cref="PluginAssemblyLoadContext"/>.
    /// </summary>
    public PluginLoadResult TryLoadFromFolder(string pluginDirectory, PluginManifest? manifest = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDirectory);
        var fullDir = Path.GetFullPath(pluginDirectory);

        if (manifest == null) {
            try {
                manifest = PluginManifest.LoadFromDirectory(fullDir);
            } catch (Exception ex) {
                return RecordResult(new(Path.GetFileName(fullDir), PluginLoadStatus.Failed, Error: $"Invalid {PluginManifest.FileName}: {ex.Message}", Exception: ex));
            }
        }

        if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason))
            return RecordResult(new(manifest.Id, PluginLoadStatus.Incompatible, manifest, reason));

        try {
            var assemblyPath = ResolveEntryAssemblyPath(fullDir, manifest);
            var alc = new PluginAssemblyLoadContext(manifest.Id, assemblyPath);
            var assembly = alc.LoadFromAssemblyPath(assemblyPath);
            var pluginType = ResolvePluginType(assembly, manifest);
            var plugin = (IPlugin)(Activator.CreateInstance(pluginType)
                ?? throw new InvalidOperationException($"Failed to instantiate plugin type '{pluginType.FullName}'."));
            return TryLoad(plugin, manifest, pluginDirectory: fullDir, isBuiltIn: false);
        } catch (Exception ex) {
            return RecordResult(new(manifest.Id, PluginLoadStatus.Failed, manifest, ex.Message, ex));
        }
    }

    static string ResolveEntryAssemblyPath(string pluginDirectory, PluginManifest manifest) {
        if (!string.IsNullOrWhiteSpace(manifest.EntryAssembly)) {
            var explicitPath = Path.Combine(pluginDirectory, manifest.EntryAssembly);
            if (!File.Exists(explicitPath))
                throw new FileNotFoundException($"Plugin '{manifest.Id}' entry assembly '{manifest.EntryAssembly}' was not found.", explicitPath);
            return explicitPath;
        }

        var idMatch = Path.Combine(pluginDirectory, manifest.Id + ".dll");
        if (File.Exists(idMatch))
            return idMatch;

        var dlls = Directory.GetFiles(pluginDirectory, "*.dll", SearchOption.TopDirectoryOnly);
        if (dlls.Length == 1)
            return dlls[0];

        throw new InvalidOperationException(
            $"Plugin '{manifest.Id}' must specify 'entryAssembly' in {PluginManifest.FileName} (found {dlls.Length} DLLs in directory).");
    }

    static Type ResolvePluginType(Assembly assembly, PluginManifest manifest) {
        if (!string.IsNullOrWhiteSpace(manifest.EntryType)) {
            var explicitType = assembly.GetType(manifest.EntryType, throwOnError: false)
                ?? throw new TypeLoadException($"Entry type '{manifest.EntryType}' was not found in '{assembly.GetName().Name}'.");
            if (!IsValidPluginType(explicitType))
                throw new InvalidOperationException($"Entry type '{manifest.EntryType}' must be a non-abstract class implementing IPlugin with a public parameterless constructor.");
            return explicitType;
        }

        Type[] exported;
        try {
            exported = assembly.GetExportedTypes();
        } catch (ReflectionTypeLoadException ex) {
            exported = ex.Types.Where(static t => t != null).ToArray()!;
        }

        var matches = exported.Where(IsValidPluginType).ToArray();
        if (matches.Length == 1)
            return matches[0];
        if (matches.Length == 0)
            throw new InvalidOperationException($"No public concrete IPlugin implementation with a parameterless constructor was found in '{assembly.GetName().Name}'.");
        throw new InvalidOperationException(
            $"Multiple IPlugin implementations found in '{assembly.GetName().Name}' ({string.Join(", ", matches.Select(static t => t.FullName))}); specify 'entryType' in {PluginManifest.FileName}.");
    }

    static bool IsValidPluginType(Type type) =>
        type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
        && typeof(IPlugin).IsAssignableFrom(type)
        && type.GetConstructor(Type.EmptyTypes) != null;
}
