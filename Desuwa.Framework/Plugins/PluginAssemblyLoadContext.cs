using System.Reflection;
using System.Runtime.Loader;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Isolated <see cref="AssemblyLoadContext"/> for an external plugin.
/// Host-shared framework and UI assemblies always delegate to <see cref="AssemblyLoadContext.Default"/>
/// to preserve type identity, while plugin-private managed and native dependencies resolve from the plugin directory.
/// </summary>
internal sealed class PluginAssemblyLoadContext : AssemblyLoadContext {
    readonly AssemblyDependencyResolver _resolver;

    public PluginAssemblyLoadContext(string pluginId, string pluginAssemblyPath)
        : base($"Desuwa.Plugin:{pluginId}", isCollectible: false) {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName) {
        if (IsHostSharedAssembly(assemblyName.Name))
            return null;

        var assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        return assemblyPath != null ? LoadFromAssemblyPath(assemblyPath) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName) {
        var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return libraryPath != null ? LoadUnmanagedDllFromPath(libraryPath) : nint.Zero;
    }

    internal static bool IsHostSharedAssembly(string? simpleName) {
        if (string.IsNullOrEmpty(simpleName))
            return false;
        return simpleName.Equals("Desuwa.Framework", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("CommunityToolkit.Mvvm", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Microsoft.Extensions.Logging.Abstractions", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Microsoft.Extensions.DependencyInjection.Abstractions", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("MicroCom.Runtime", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Avalonia", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Avalonia.", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("FluentAvalonia", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("FluentAvalonia.", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("FluentIcons", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("FluentIcons.", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("SkiaSharp", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("HarfBuzzSharp", StringComparison.OrdinalIgnoreCase);
    }
}
