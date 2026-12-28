namespace Desuwa.Framework.Plugins;

internal enum PluginOrigin { Installed, Development }
internal sealed record PluginCandidate(PluginManifest Manifest, string Directory, PluginOrigin Origin);
internal sealed record PluginDiscovery(IReadOnlyList<PluginCandidate> Candidates, IReadOnlyList<PluginLoadResult> Errors);

internal sealed partial class PluginLoader {
    public static PluginDiscovery Discover(string pluginsDirectory, IReadOnlyList<string>? externalPluginDirectories = null) {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var candidates = new List<PluginCandidate>();
        var errors = new List<PluginLoadResult>();
        foreach (var root in externalPluginDirectories ?? []) Scan(root, true);
        if (!string.IsNullOrWhiteSpace(pluginsDirectory)) Scan(pluginsDirectory, false);
        return new(candidates, errors);

        void Scan(string path, bool dev) {
            try {
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!dev && !Directory.Exists(path) && !File.Exists(path)) return;
                if (dev && File.Exists(Path.Combine(path, PluginManifest.FileName))) {
                    Read(path, true);
                    return;
                }
                var dirs = Directory.GetDirectories(path);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (var dir in dirs)
                    if (File.Exists(Path.Combine(dir, PluginManifest.FileName))) Read(dir, dev);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                Failure(path, dev, ex);
            }
        }

        void Read(string path, bool dev) {
            try {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) {
                    if (!dev) throw new IOException("安装目录不能是链接。");
                    path = Directory.ResolveLinkTarget(path, true)!.FullName;
                }
                if (!seen.Add(path)) return;
                candidates.Add(new(PluginManifest.LoadFromDirectory(path), path, dev ? PluginOrigin.Development : PluginOrigin.Installed));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or NotSupportedException) {
                Failure(path, dev, ex);
            }
        }

        void Failure(string path, bool dev, Exception ex) => errors.Add(new(Path.GetFileName(path), PluginLoadStatus.Failed,
            Error: $"{path}: {ex.Message}", Exception: ex, PluginDirectory: path, IsDevOverride: dev));
    }

    public IReadOnlyList<PluginLoadResult> LoadDiscovered(PluginDiscovery discovery,
        IReadOnlySet<string>? disabledPluginIds = null, bool safeMode = false, Action<PluginCandidate>? beforeLoad = null) {
        int start = _results.Count;
        foreach (var error in discovery.Errors) AddResult(error);
        var executable = new Dictionary<string, PluginCandidate>(StringComparer.Ordinal);
        var reserved = new HashSet<string>(_loaded, StringComparer.OrdinalIgnoreCase);
        foreach (var group in discovery.Candidates.GroupBy(c => c.Manifest.Id, StringComparer.OrdinalIgnoreCase)) {
            bool development = group.Any(c => c.Origin == PluginOrigin.Development);
            bool duplicate = group.Count(c => (c.Origin == PluginOrigin.Development) == development) > 1;
            foreach (var item in group) {
                var manifest = item.Manifest;
                bool dev = item.Origin == PluginOrigin.Development;
                if (reserved.Contains(group.Key)) Report(item, PluginLoadStatus.Conflict, "与已加载插件 ID 冲突。");
                else if (!dev && development) Report(item, PluginLoadStatus.Shadowed);
                else if (duplicate) Report(item, PluginLoadStatus.Conflict, "相同插件 ID：" + string.Join("、", group.Select(c => c.Directory)));
                else if (!dev && disabledPluginIds?.Contains(manifest.Id) == true) Report(item, PluginLoadStatus.Disabled);
                else if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason)) Report(item, PluginLoadStatus.Incompatible, reason);
                else if (safeMode) Report(item, PluginLoadStatus.SafeMode);
                else executable.Add(manifest.Id, item);
            }
        }
        var ordered = OrderByDependencies(executable.Values.Select(c => c.Manifest).ToArray(), _loaded, out var unresolved);
        foreach (var (manifest, reason) in unresolved) Report(executable[manifest.Id], PluginLoadStatus.Failed, reason);
        foreach (var manifest in ordered) {
            var item = executable[manifest.Id];
            if (manifest.Dependencies.FirstOrDefault(dep => !_loaded.Contains(dep)) is { } blocked) {
                Report(item, PluginLoadStatus.Failed, $"依赖项 {blocked} 未加载。");
                continue;
            }
            beforeLoad?.Invoke(item);
            TryLoadFromFolder(item.Directory, manifest, item.Origin == PluginOrigin.Development);
        }
        return _results.GetRange(start, _results.Count - start);

        void Report(PluginCandidate item, PluginLoadStatus status, string? reason = null) =>
            AddResult(new(item.Manifest.Id, status, item.Manifest, reason, PluginDirectory: item.Directory,
                IsDevOverride: item.Origin == PluginOrigin.Development));
    }
}
