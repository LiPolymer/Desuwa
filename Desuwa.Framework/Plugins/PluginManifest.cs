using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desuwa.Framework.Plugins;

/// <summary>
/// Declarative metadata loaded from a plugin folder's <c>plugin.json</c> before loading its assembly.
/// Pure data (no UI dependencies).
/// </summary>
public sealed record PluginManifest {
    public const string FileName = "plugin.json";

    static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string? Author { get; init; }
    public string? Description { get; init; }
    public string? EntryAssembly { get; init; }
    public string? EntryType { get; init; }
    public string? MinApiVersion { get; init; }
    public string? Icon { get; init; }
    public string? Readme { get; init; }
    public string? Url { get; init; }
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>Optional in-memory or embedded Markdown README supplied by code-registered (built-in) plugins.</summary>
    [JsonIgnore]
    public string? InlineReadme { get; init; }

    /// <summary>Parsed <see cref="MinApiVersion"/>, or <see langword="null"/> when omitted.</summary>
    [JsonIgnore]
    public Version? ParsedMinApiVersion => string.IsNullOrWhiteSpace(MinApiVersion)
        ? null
        : System.Version.TryParse(MinApiVersion.Trim(), out var parsed)
            ? PluginApiVersion.Normalize(parsed)
            : throw new FormatException($"Invalid minApiVersion '{MinApiVersion}' in plugin '{Id}'.");

    /// <summary>Validates manifest fields and rejects invalid IDs, versions, or unsafe relative assembly paths.</summary>
    public void Validate() {
        ValidatePluginId(Id, nameof(Id));
        if (string.IsNullOrWhiteSpace(Name))
            throw new ArgumentException($"Plugin '{Id}' must declare a non-empty name.", nameof(Name));
        if (string.IsNullOrWhiteSpace(Version) || !IsValidVersionString(Version))
            throw new ArgumentException($"Plugin '{Id}' declares invalid version '{Version}'.", nameof(Version));
        if (!string.IsNullOrWhiteSpace(MinApiVersion) && !System.Version.TryParse(MinApiVersion.Trim(), out _))
            throw new ArgumentException($"Plugin '{Id}' declares invalid minApiVersion '{MinApiVersion}'.", nameof(MinApiVersion));
        if (EntryAssembly != null) {
            if (string.IsNullOrWhiteSpace(EntryAssembly))
                throw new ArgumentException($"Plugin '{Id}' has an empty entryAssembly.", nameof(EntryAssembly));
            if (Path.IsPathRooted(EntryAssembly) ||
                EntryAssembly.Contains("..", StringComparison.Ordinal) ||
                EntryAssembly.IndexOfAny(['/', '\\']) >= 0)
                throw new ArgumentException($"Plugin '{Id}' entryAssembly '{EntryAssembly}' must be a simple file name inside the plugin directory.", nameof(EntryAssembly));
        }
        ValidateRelativeAssetPath(Icon, nameof(Icon));
        ValidateRelativeAssetPath(Readme, nameof(Readme));
        if (Dependencies != null && Dependencies.Count > 0) {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dep in Dependencies) {
                ValidatePluginId(dep, nameof(Dependencies));
                if (string.Equals(dep, Id, StringComparison.Ordinal))
                    throw new ArgumentException($"Plugin '{Id}' cannot depend on itself.", nameof(Dependencies));
                if (!seen.Add(dep))
                    throw new ArgumentException($"Plugin '{Id}' lists duplicate dependency '{dep}'.", nameof(Dependencies));
            }
        }
    }

    public static PluginManifest Parse(string json) {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions)
            ?? throw new JsonException("Plugin manifest JSON is empty or null.");
        manifest = manifest with { Dependencies = manifest.Dependencies ?? [] };
        manifest.Validate();
        return manifest;
    }

    public static PluginManifest LoadFromFile(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path));
    }

    public static PluginManifest LoadFromDirectory(string directory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return LoadFromFile(Path.Combine(directory, FileName));
    }

    public string ToJson() {
        Validate();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static PluginManifest ForBuiltIn(string id, string? name = null, string? version = null) => new() {
        Id = id,
        Name = string.IsNullOrWhiteSpace(name) ? id : name,
        Version = string.IsNullOrWhiteSpace(version) ? PluginApiVersion.Current.ToString() : version,
        MinApiVersion = PluginApiVersion.Current.ToString()
    };

    internal static void ValidatePluginId(string id, string paramName) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, paramName);
        if (id.Length > 128 || !char.IsAsciiLetterOrDigit(id[0]) || id.EndsWith('.') || id.Contains("..") ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) || IsDeviceName(id))
            throw new ArgumentException($"Invalid plugin ID '{id}'.", paramName);
    }

    internal static bool IsDeviceName(string name) {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "AUX" or "NUL" or "PRN" or "CLOCK$" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³';
    }

    static bool IsValidVersionString(string version) {
        var trimmed = version.Trim();
        var core = trimmed.Split(['-', '+'], 2)[0];
        return System.Version.TryParse(core, out _);
    }

    void ValidateRelativeAssetPath(string? relative, string paramName) {
        if (relative == null) return;
        if (string.IsNullOrWhiteSpace(relative) ||
            Path.IsPathRooted(relative) ||
            relative.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"Plugin '{Id}' {paramName} '{relative}' must be a safe relative path inside the plugin directory.", paramName);
    }
}
