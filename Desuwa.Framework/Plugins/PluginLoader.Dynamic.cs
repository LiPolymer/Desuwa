using System.IO.Compression;
using System.Reflection;

namespace Desuwa.Framework.Plugins;

public sealed partial class PluginLoader {
    public const string UninstallMarkerFileName = ".uninstall";

    /// <summary>
    /// Removes any plugin directories marked with <c>.uninstall</c> before assemblies are loaded.
    /// Must be called on startup prior to <see cref="LoadFromDirectory"/> so Windows DLL locks do not block deletion.
    /// </summary>
    public static int ProcessPendingUninstalls(string pluginsDirectory) {
        if (string.IsNullOrWhiteSpace(pluginsDirectory) || !Directory.Exists(pluginsDirectory))
            return 0;

        int removed = 0;
        string[] subdirs;
        try {
            subdirs = Directory.GetDirectories(pluginsDirectory);
        } catch (Exception) {
            return 0;
        }

        foreach (var dir in subdirs) {
            var marker = Path.Combine(dir, UninstallMarkerFileName);
            if (!File.Exists(marker))
                continue;
            try {
                Directory.Delete(dir, recursive: true);
                removed++;
            } catch (Exception) {
                // Best effort; will retry next startup if still locked.
            }
        }
        return removed;
    }

    public static bool IsMarkedForUninstall(string? pluginDirectory) =>
        !string.IsNullOrWhiteSpace(pluginDirectory) && File.Exists(Path.Combine(pluginDirectory, UninstallMarkerFileName));

    public static void SetMarkedForUninstall(string pluginDirectory, bool uninstall) {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDirectory);
        var marker = Path.Combine(pluginDirectory, UninstallMarkerFileName);
        if (uninstall)
            File.WriteAllText(marker, string.Empty);
        else if (File.Exists(marker))
            File.Delete(marker);
    }

    /// <summary>Reads and validates <c>plugin.json</c> from a local plugin <c>.zip</c> archive.</summary>
    public static PluginManifest ReadManifestFromZip(string zipPath) {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = FindManifestEntry(archive)
            ?? throw new InvalidDataException($"Archive '{Path.GetFileName(zipPath)}' does not contain {PluginManifest.FileName}.");
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return PluginManifest.Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// Extracts a validated plugin <c>.zip</c> archive into <c>&lt;pluginsDirectory&gt;/&lt;id&gt;</c>.
    /// Rejects zip-slip path traversal entries.
    /// </summary>
    public static PluginManifest InstallFromZip(string zipPath, string pluginsDirectory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsDirectory);

        using var archive = ZipFile.OpenRead(zipPath);
        var manifestEntry = FindManifestEntry(archive)
            ?? throw new InvalidDataException($"Archive '{Path.GetFileName(zipPath)}' does not contain {PluginManifest.FileName}.");

        PluginManifest manifest;
        using (var stream = manifestEntry.Open())
        using (var reader = new StreamReader(stream))
            manifest = PluginManifest.Parse(reader.ReadToEnd());

        // Strip common root folder prefix if plugin.json lives one level down (e.g. "my-plugin/plugin.json").
        var prefix = manifestEntry.FullName.Contains('/')
            ? manifestEntry.FullName[..(manifestEntry.FullName.LastIndexOf('/') + 1)]
            : string.Empty;

        var targetDir = Path.GetFullPath(Path.Combine(pluginsDirectory, manifest.Id));
        var targetRoot = targetDir.EndsWith(Path.DirectorySeparatorChar) ? targetDir : targetDir + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(targetDir);

        foreach (var entry in archive.Entries) {
            var fullName = entry.FullName.Replace('\\', '/');
            if (!string.IsNullOrEmpty(prefix)) {
                if (!fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                fullName = fullName[prefix.Length..];
            }
            if (string.IsNullOrEmpty(fullName) || fullName.EndsWith('/'))
                continue;

            var destPath = Path.GetFullPath(Path.Combine(targetDir, fullName));
            if (!destPath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes the plugin directory.");

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.ExtractToFile(destPath, overwrite: true);
        }

        SetMarkedForUninstall(targetDir, false);
        return manifest;
    }

    static ZipArchiveEntry? FindManifestEntry(ZipArchive archive) {
        ZipArchiveEntry? direct = null;
        ZipArchiveEntry? nested = null;
        foreach (var entry in archive.Entries) {
            var norm = entry.FullName.Replace('\\', '/');
            if (norm.Equals(PluginManifest.FileName, StringComparison.OrdinalIgnoreCase)) {
                direct = entry;
                break;
            }
            var slash = norm.IndexOf('/');
            if (slash > 0 && norm[(slash + 1)..].Equals(PluginManifest.FileName, StringComparison.OrdinalIgnoreCase))
                nested ??= entry;
        }
        return direct ?? nested;
    }

    /// <summary>
    /// Discovers and loads external plugins from <paramref name="externalPluginDirectories"/> (<c>--extPlugDir</c>)
    /// and subdirectories of <paramref name="pluginsDirectory"/>.
    /// Any plugin ID found in <paramref name="externalPluginDirectories"/> overrides an installed plugin with the same ID.
    /// </summary>
    public IReadOnlyList<PluginLoadResult> LoadFromDirectory(
        string pluginsDirectory,
        IReadOnlySet<string>? disabledPluginIds = null,
        IReadOnlyList<string>? externalPluginDirectories = null) {
        var batchResults = new List<PluginLoadResult>();
        var candidates = new List<PluginManifest>();
        var metaById = new Dictionary<string, (string Dir, bool IsDevOverride)>(StringComparer.Ordinal);
        var devOverrideIds = new HashSet<string>(StringComparer.Ordinal);

        // 1. Scan --extPlugDir dev directories first so they override installed plugins with the same ID.
        if (externalPluginDirectories != null) {
            foreach (var rawDir in externalPluginDirectories) {
                if (string.IsNullOrWhiteSpace(rawDir))
                    continue;
                var fullDir = Path.GetFullPath(rawDir);
                if (!Directory.Exists(fullDir)) {
                    batchResults.Add(RecordResult(new(Path.GetFileName(fullDir), PluginLoadStatus.Failed,
                        Error: $"External plugin directory not found: {fullDir}", PluginDirectory: fullDir, IsDevOverride: true)));
                    continue;
                }

                if (File.Exists(Path.Combine(fullDir, PluginManifest.FileName))) {
                    DiscoverFolder(fullDir, isDevOverride: true);
                } else {
                    foreach (var sub in SafeGetSubdirectories(fullDir, batchResults, isDevOverride: true)) {
                        if (File.Exists(Path.Combine(sub, PluginManifest.FileName)))
                            DiscoverFolder(sub, isDevOverride: true);
                    }
                }
            }
        }

        // 2. Scan installed plugins directory, skipping any plugin ID already overridden by --extPlugDir.
        if (!string.IsNullOrWhiteSpace(pluginsDirectory) && Directory.Exists(pluginsDirectory)) {
            foreach (var sub in SafeGetSubdirectories(pluginsDirectory, batchResults, isDevOverride: false)) {
                if (File.Exists(Path.Combine(sub, PluginManifest.FileName)))
                    DiscoverFolder(sub, isDevOverride: false);
            }
        }

        var ordered = OrderByDependencies(candidates, _loaded, out var unresolved);
        foreach (var (manifest, reason) in unresolved) {
            metaById.TryGetValue(manifest.Id, out var meta);
            batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Failed, manifest, reason,
                PluginDirectory: meta.Dir, IsDevOverride: meta.IsDevOverride)));
        }

        foreach (var manifest in ordered) {
            var (dir, isDevOverride) = metaById[manifest.Id];
            batchResults.Add(TryLoadFromFolder(dir, manifest, isDevOverride));
        }

        return batchResults;

        void DiscoverFolder(string dir, bool isDevOverride) {
            var manifestPath = Path.Combine(dir, PluginManifest.FileName);
            PluginManifest manifest;
            try {
                manifest = PluginManifest.LoadFromFile(manifestPath);
            } catch (Exception ex) {
                var fallbackId = Path.GetFileName(dir);
                batchResults.Add(RecordResult(new(fallbackId, PluginLoadStatus.Failed,
                    Error: $"Invalid {PluginManifest.FileName}: {ex.Message}", Exception: ex,
                    PluginDirectory: dir, IsDevOverride: isDevOverride)));
                return;
            }

            if (!isDevOverride && devOverrideIds.Contains(manifest.Id))
                return;

            if (isDevOverride)
                devOverrideIds.Add(manifest.Id);

            if (!isDevOverride && disabledPluginIds != null && disabledPluginIds.Contains(manifest.Id)) {
                batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Disabled, manifest,
                    PluginDirectory: dir, IsDevOverride: false)));
                return;
            }

            if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason)) {
                batchResults.Add(RecordResult(new(manifest.Id, PluginLoadStatus.Incompatible, manifest, reason,
                    PluginDirectory: dir, IsDevOverride: isDevOverride)));
                return;
            }

            candidates.Add(manifest);
            metaById.TryAdd(manifest.Id, (dir, isDevOverride));
        }
    }

    string[] SafeGetSubdirectories(string root, List<PluginLoadResult> batchResults, bool isDevOverride) {
        try {
            var subdirs = Directory.GetDirectories(root);
            Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
            return subdirs;
        } catch (Exception ex) {
            batchResults.Add(RecordResult(new(Path.GetFileName(root), PluginLoadStatus.Failed,
                Error: ex.Message, Exception: ex, PluginDirectory: root, IsDevOverride: isDevOverride)));
            return [];
        }
    }

    /// <summary>
    /// Loads a single external plugin from <paramref name="pluginDirectory"/> using its <c>plugin.json</c> manifest
    /// and an isolated <see cref="PluginAssemblyLoadContext"/>.
    /// </summary>
    public PluginLoadResult TryLoadFromFolder(string pluginDirectory, PluginManifest? manifest = null, bool isDevOverride = false) {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDirectory);
        var fullDir = Path.GetFullPath(pluginDirectory);

        if (manifest == null) {
            try {
                manifest = PluginManifest.LoadFromDirectory(fullDir);
            } catch (Exception ex) {
                return RecordResult(new(Path.GetFileName(fullDir), PluginLoadStatus.Failed,
                    Error: $"Invalid {PluginManifest.FileName}: {ex.Message}", Exception: ex,
                    PluginDirectory: fullDir, IsDevOverride: isDevOverride));
            }
        }

        if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason))
            return RecordResult(new(manifest.Id, PluginLoadStatus.Incompatible, manifest, reason,
                PluginDirectory: fullDir, IsDevOverride: isDevOverride));

        try {
            var assemblyPath = ResolveEntryAssemblyPath(fullDir, manifest);
            var alc = new PluginAssemblyLoadContext(manifest.Id, assemblyPath);
            var assembly = alc.LoadFromAssemblyPath(assemblyPath);
            var pluginType = ResolvePluginType(assembly, manifest);
            var plugin = (IPlugin)(Activator.CreateInstance(pluginType)
                ?? throw new InvalidOperationException($"Failed to instantiate plugin type '{pluginType.FullName}'."));
            return TryLoad(plugin, manifest, pluginDirectory: fullDir, isBuiltIn: false, isDevOverride: isDevOverride);
        } catch (Exception ex) {
            return RecordResult(new(manifest.Id, PluginLoadStatus.Failed, manifest, ex.Message, ex,
                PluginDirectory: fullDir, IsDevOverride: isDevOverride));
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
