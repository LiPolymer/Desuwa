using System.Reflection;

namespace Desuwa.Framework.Plugins;

internal sealed partial class PluginLoader {

    public IReadOnlyList<PluginLoadResult> LoadFromDirectory(string pluginsDirectory,
        IReadOnlySet<string>? disabledPluginIds = null, IReadOnlyList<string>? externalPluginDirectories = null) =>
        LoadDiscovered(Discover(pluginsDirectory, externalPluginDirectories), disabledPluginIds);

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

        try {
            manifest.Validate();
            if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason))
                return RecordResult(new(manifest.Id, PluginLoadStatus.Incompatible, manifest, reason,
                    PluginDirectory: fullDir, IsDevOverride: isDevOverride));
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

    public static string ResolveEntryAssemblyPath(string pluginDirectory, PluginManifest manifest) {
        manifest.Validate();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginDirectory));
        var path = Path.Combine(root, manifest.EntryAssembly ?? manifest.Id + ".dll");
        if (manifest.EntryAssembly == null && !File.Exists(path)) {
            var dlls = Directory.GetFiles(root, "*.dll", SearchOption.TopDirectoryOnly);
            if (dlls.Length != 1)
                throw new InvalidDataException($"Plugin '{manifest.Id}' must specify entryAssembly (found {dlls.Length} DLLs).");
            path = dlls[0];
        }
        path = Path.GetFullPath(path);
        if (Path.GetDirectoryName(path) != root || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':') || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Invalid or missing entry assembly: {path}");
        return path;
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
