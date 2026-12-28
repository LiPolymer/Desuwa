using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal enum PluginBootMode { Normal, Prompt, Safe, Busy, Exit }
internal sealed record PluginBootRecord(string Stage, string? PluginId, string? Version, string[] Loaded);

internal sealed class PluginStartup(string baseDirectory, PluginLoader loader, AppSettings settings, string[] args) : IDisposable {
    readonly string[] _development = App.ParseExternalPluginDirectories(args).ToArray();
    readonly ILogger _log = loader.LoggerFactory.CreateLogger("PluginStartup");
    FileStream? _lease;
    string Marker => Path.Combine(Store.State, "startup.json");
    internal string SettingsPath { get; } = Path.Combine(baseDirectory, "settings.json");
    internal string DataRoot { get; } = Path.Combine(baseDirectory, "plugin-data");
    internal PluginInstallStore Store { get; } = new(baseDirectory);
    internal PluginDiscovery Discovery { get; private set; } = new([], []);
    internal PluginBootRecord? Previous { get; private set; }
    internal PluginBootRecord? Progress { get; private set; }
    internal bool SafeMode { get; private set; }
    internal bool Silent { get; } = args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> BuiltIns => loader.Results.Where(r => r.IsBuiltIn && r.Status == PluginLoadStatus.Loaded)
        .Select(r => r.PluginId).ToHashSet(StringComparer.Ordinal);
    internal string[] RestartArguments => ["--restart-from", Environment.ProcessId.ToString(), .. _development.Select(dir => "--extPlugDir=" + dir)];
    internal event Action? Updated;

    async Task<bool> WaitForPreviousAsync() {
        int index = Array.FindIndex(args, a => a.Equals("--restart-from", StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out var pid) || pid <= 0 || pid == Environment.ProcessId)
            return true;
        try {
            using var process = Process.GetProcessById(pid);
            if (!string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return true;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            return true;
        } catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return true; // Already gone or inaccessible. The lease is still authoritative.
        }
    }

    internal async Task<PluginBootMode> DecideAsync() {
        if (!await WaitForPreviousAsync()) return PluginBootMode.Busy;
        try {
            var state = Directory.CreateDirectory(Store.State);
            if (state.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("插件状态目录不能是链接。");
            _lease = File.Open(Path.Combine(Store.State, "host.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (File.Exists(Marker)) {
                try {
                    Previous = JsonSerializer.Deserialize<PluginBootRecord>(File.ReadAllBytes(Marker));
                } catch (JsonException) { Previous = null; }
                if (Previous is not { Stage.Length: > 0, Loaded: not null }) Previous = new("未知阶段", null, null, []);
            }
        } catch (IOException ex) when (_lease == null && (ex.HResult & 0xffff) is 32 or 33) {
            return PluginBootMode.Busy;
        } catch (Exception ex) when (PluginInstallStore.StorageError(ex)) {
            Store.DisableWrites($"无法写入插件状态，只读启动：{ex.Message}");
            return PluginBootMode.Safe;
        }
        if (args.Contains("--safe-mode", StringComparer.OrdinalIgnoreCase)) {
            _log.LogWarning("Booting in Safe Mode (--safe-mode).");
            return PluginBootMode.Safe;
        }
        var mode = Previous == null ? PluginBootMode.Normal : Silent ? PluginBootMode.Safe : PluginBootMode.Prompt;
        if (Previous != null)
            _log.LogWarning("Previous startup did not finish (stage: {Stage}, plugin: {PluginId}); boot mode = {Mode}.",
                Previous.Stage, Previous.PluginId ?? "none", mode);
        return mode;
    }

    internal void Start(PluginBootMode mode) {
        if (mode is not (PluginBootMode.Safe or PluginBootMode.Normal) || _lease == null && !Store.ReadOnly)
            throw new InvalidOperationException("尚未确定插件启动模式。");
        SafeMode = mode == PluginBootMode.Safe || Store.ReadOnly;
        try { Stage("Preparing"); }
        catch (Exception ex) when (PluginInstallStore.StorageError(ex)) {
            Store.DisableWrites($"无法写入启动记录，只读启动：{ex.Message}");
            SafeMode = true;
        }
        Store.RecoverInterrupted();
        SafeMode |= Store.ReadOnly;
        Discovery = PluginLoader.Discover(Store.Plugins, _development);
        Store.BeginBoot(Discovery, settings.DisabledPlugins, SafeMode, BuiltIns);
        SafeMode |= Store.ReadOnly;
        if (!SafeMode) Discovery = PluginLoader.Discover(Store.Plugins, _development);
        var allowed = Discovery with { Candidates = Discovery.Candidates.Where(c => !Store.BlockedDirectories.Contains(c.Directory)).ToArray() };
        var results = loader.LoadDiscovered(allowed, settings.DisabledPlugins, SafeMode, candidate => Stage("Loading", candidate));
        if (!SafeMode) Store.RecordResults(results);
        foreach (var notice in Store.Notices)
            _log.LogWarning("{Notice}", notice);
        Stage("Services");
    }

    internal void Stage(string stage, PluginCandidate? candidate = null) {
        Progress = new(stage, candidate?.Manifest.Id, candidate == null ? null : Telemetry.Scrub(candidate.Manifest.Version),
            loader.Results.Where(r => r.Status == PluginLoadStatus.Loaded)
                .Select(r => $"{r.PluginId}@{Telemetry.Scrub(r.Manifest?.Version)}").ToArray());
        if (!SafeMode) PluginInstallStore.WriteJson(Marker, Progress);
    }

    internal void CompleteBoot() {
        if (!Store.ReadOnly) {
            if (!SafeMode) Store.CompleteBoot();
            File.Delete(Marker);
        }
        Progress = Progress! with { Stage = SafeMode ? "SafeMode" : "Ready" };
        _log.LogInformation("Plugin startup completed ({Stage}).", Progress.Stage);
        Updated?.Invoke();
    }

    public void Dispose() => _lease?.Dispose();
}
