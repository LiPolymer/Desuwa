using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

internal sealed record CrashRecord(
    string Version,
    DateTimeOffset Time,
    string Source,
    bool Fatal,
    string? EventId,
    string ExceptionType,
    string Message,
    string Details) {
    // Where this record was written; not part of the file itself.
    [JsonIgnore] public string? FilePath { get; init; }
    public PluginBootRecord? Plugins { get; init; }

    string PluginSummary => Plugins == null ? "" : $"插件阶段：{Plugins.Stage} {Plugins.PluginId} {Plugins.Version}\n已加载：{string.Join(", ", Plugins.Loaded ?? [])}\n";

    internal string ToReportText() =>
        $"Desuwa {Version}\n时间：{Time:yyyy-MM-dd HH:mm:ss zzz}\n来源：{Source}（{(Fatal ? "致命" : "可恢复")}）\n" +
        $"事件 ID：{EventId ?? "未上报"}\n{PluginSummary}\n{Details}";
}

// Process-wide last line of defence. A fatal error cannot safely show UI from the dying process,
// so it writes a report and starts a fresh process that only displays the crash page.
internal static class CrashReporter {
    internal const string ReportFlag = "--crash-report";
    const int KeptReports = 20;
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    static int _fatal;
    internal static Func<PluginBootRecord?>? PluginProgress { get; set; }
    internal static ILogger? Logger { get; set; }

    internal static string LogDirectory => Path.Combine(AppSettings.DefaultDirectory, "logs");

    internal static bool TryGetReportPath(string[] args, out string path) {
        path = string.Empty;
        int index = Array.FindIndex(args, a => a.Equals(ReportFlag, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length)
            return false;
        path = args[index + 1];
        return true;
    }

    internal static void InstallProcessHandlers() {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => {
            if (Interlocked.Exchange(ref _fatal, 1) != 0)
                return;
            var exception = e.ExceptionObject as Exception ?? new InvalidOperationException(Convert.ToString(e.ExceptionObject));
            var record = Capture(exception, "AppDomain.UnhandledException", fatal: true);
            if (e.IsTerminating)
                Relaunch(record);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => {
            e.SetObserved();
            var flattened = e.Exception.Flatten();
            if (flattened.InnerExceptions.All(inner => inner is OperationCanceledException))
                return;
            Capture(flattened, "TaskScheduler.UnobservedTaskException", fatal: false);
        };
    }

    internal static CrashRecord Capture(Exception exception, string source, bool fatal) {
        Logger?.Log(fatal ? LogLevel.Critical : LogLevel.Error, exception, "Unhandled exception from {Source}: {Message}", source, exception.Message);
        var eventId = Telemetry.Capture(exception, source, fatal);
        var record = new CrashRecord(Telemetry.Version, DateTimeOffset.Now, source, fatal, eventId,
            exception.GetType().FullName ?? exception.GetType().Name,
            Telemetry.Scrub(exception.Message), Telemetry.Scrub(exception.ToString())) { Plugins = PluginProgress?.Invoke() };
        try {
            Directory.CreateDirectory(LogDirectory);
            var path = Path.Combine(LogDirectory, $"crash-{record.Time:yyyyMMdd-HHmmss-fff}.json");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions));
            record = record with { FilePath = path };
            Prune();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // A full or read-only disk must not turn a crash into a second crash.
        }
        return record;
    }

    internal static CrashRecord? Read(string path) {
        try {
            var record = JsonSerializer.Deserialize<CrashRecord>(File.ReadAllBytes(path), JsonOptions);
            return record == null ? null : record with { FilePath = path };
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }
    }

    internal static void Relaunch(CrashRecord record) {
        if (record.FilePath != null)
            StartSelf(ReportFlag, record.FilePath);
    }

    internal static void StartSelf(params string[] arguments) {
        if (Environment.ProcessPath is not { } executable)
            return;
        try {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false };
            // `dotnet Desuwa.dll` runs as dotnet.exe; the entry assembly must be passed back in.
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
                Environment.GetCommandLineArgs() is [var entry, ..])
                info.ArgumentList.Add(entry);
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);
            Process.Start(info)?.Dispose();
        } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
            Logger?.LogError(ex, "Could not restart Desuwa.");
        }
    }

    internal static void OpenLogDirectory() {
        try {
            Directory.CreateDirectory(LogDirectory);
            Process.Start(new ProcessStartInfo(LogDirectory) { UseShellExecute = true })?.Dispose();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                         or System.ComponentModel.Win32Exception) {
            Logger?.LogWarning(ex, "Could not open log folder '{LogDirectory}'.", LogDirectory);
        }
    }

    static void Prune() {
        var stale = new DirectoryInfo(LogDirectory).EnumerateFiles("crash-*.json")
            .OrderByDescending(file => file.Name, StringComparer.Ordinal).Skip(KeptReports);
        foreach (var file in stale) {
            try {
                file.Delete();
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Old reports are a convenience, not state.
            }
        }
    }
}
