using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Read-only host environment supplied to a plugin via <see cref="PluginBuilder.Environment"/>.
/// Provides safe access to the plugin's install directory, writable data directory, host API version, and logger.
/// </summary>
public sealed class PluginEnvironment {
    readonly ILoggerFactory _loggerFactory;

    public PluginEnvironment(
        string pluginId,
        string dataDirectory,
        PluginManifest? manifest = null,
        string? pluginDirectory = null,
        bool isBuiltIn = false,
        ILoggerFactory? loggerFactory = null) {
        PluginManifest.ValidatePluginId(pluginId, nameof(pluginId));
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        PluginId = pluginId;
        DataDirectory = Path.GetFullPath(dataDirectory);
        Manifest = manifest;
        PluginDirectory = string.IsNullOrWhiteSpace(pluginDirectory) ? null : Path.GetFullPath(pluginDirectory);
        IsBuiltIn = isBuiltIn;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        Logger = _loggerFactory.CreateLogger($"plugin:{pluginId}");
    }

    public string PluginId { get; }
    public PluginManifest? Manifest { get; }

    /// <summary>Category-scoped logger for this plugin (<c>plugin:&lt;id&gt;</c>).</summary>
    public ILogger Logger { get; }

    /// <summary>Creates a sub-category logger scoped under this plugin (<c>plugin:&lt;id&gt;.&lt;subCategory&gt;</c>).</summary>
    public ILogger CreateLogger(string subCategory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(subCategory);
        return new SubLogger(_loggerFactory.CreateLogger($"plugin:{PluginId}.{subCategory.Trim()}"), PluginId);
    }

    // A dotted category alone cannot distinguish plugin "a.b" from subcategory "b" of "a".
    sealed class SubLogger(ILogger inner, string id) : ILogger {
        readonly KeyValuePair<string, object?>[] _scope = [new("PluginId", id)];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel level) => inner.IsEnabled(level);
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            if (!inner.IsEnabled(level)) return;
            using var scope = inner.BeginScope(_scope);
            inner.Log(level, eventId, state, exception, formatter);
        }
    }

    /// <summary>Directory containing the plugin's assembly and bundled static assets, or <see langword="null"/> for built-in plugins.</summary>
    public string? PluginDirectory { get; }

    /// <summary>Writable per-plugin directory for persistent settings or caches (created on demand via <see cref="EnsureDataDirectory"/>).</summary>
    public string DataDirectory { get; }

    /// <summary>Host framework API version.</summary>
    public Version ApiVersion => PluginApiVersion.Current;

    public bool IsBuiltIn { get; }

    /// <summary>Creates <see cref="DataDirectory"/> if it does not yet exist and returns its full path.</summary>
    public string EnsureDataDirectory() {
        Directory.CreateDirectory(DataDirectory);
        return DataDirectory;
    }

    /// <summary>
    /// Resolves a relative path inside <see cref="PluginDirectory"/>, rejecting rooted paths or <c>..</c> escapes.
    /// Returns <see langword="null"/> when <see cref="PluginDirectory"/> is unavailable.
    /// </summary>
    public string? ResolveAssetPath(string relativePath) {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (PluginDirectory == null)
            return null;
        if (Path.IsPathRooted(relativePath))
            throw new ArgumentException("Asset path must be relative to the plugin directory.", nameof(relativePath));

        var fullRoot = EnsureTrailingSeparator(PluginDirectory);
        var combined = Path.GetFullPath(Path.Combine(PluginDirectory, relativePath));
        if (!combined.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Asset path '{relativePath}' escapes the plugin directory.", nameof(relativePath));
        return combined;
    }

    static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
