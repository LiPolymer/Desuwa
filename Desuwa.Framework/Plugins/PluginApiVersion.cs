namespace Desuwa.Framework.Plugins;

/// <summary>
/// Semantic API version contract for <c>Desuwa.Framework</c> plugins.
/// External plugins declare <c>minApiVersion</c> in <c>plugin.json</c> so the host can reject
/// incompatible binaries before loading them into an <c>AssemblyLoadContext</c>.
/// </summary>
public static class PluginApiVersion {
    /// <summary>Current plugin framework API version exposed by this host build.</summary>
    public static Version Current { get; } = new(1, 0, 0);

    /// <summary>Oldest plugin framework API version still supported by this host build.</summary>
    public static Version MinimumSupported { get; } = new(1, 0, 0);

    /// <summary>
    /// Checks whether a plugin requiring <paramref name="minApiVersion"/> is compatible with this host.
    /// Major versions must match, and <paramref name="minApiVersion"/> must be within [<see cref="MinimumSupported"/>, <see cref="Current"/>].
    /// </summary>
    public static bool IsCompatible(Version? minApiVersion, out string? reason) {
        if (minApiVersion == null) {
            reason = null;
            return true;
        }
        var normalized = Normalize(minApiVersion);
        if (normalized.Major != Current.Major) {
            reason = $"Plugin targets API v{normalized} which is incompatible with host API v{Current}.";
            return false;
        }
        if (normalized > Current) {
            reason = $"Plugin requires API v{normalized}, but host only provides API v{Current}.";
            return false;
        }
        if (normalized < MinimumSupported) {
            reason = $"Plugin targets obsolete API v{normalized}; minimum supported API is v{MinimumSupported}.";
            return false;
        }
        reason = null;
        return true;
    }

    internal static Version Normalize(Version version) =>
        new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));
}
