using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Sentry;

namespace Desuwa.Services;

// EA builds force crash telemetry on. Everything here is best-effort: reporting must never
// prevent the app from starting, and must never hide the original failure.
internal static class Telemetry {
    // A DSN is a write-only ingest key, safe to ship in the client.
    const string Dsn = "https://d7e985970ce5f5c026c8ec57f984398f@o4508585356165120.ingest.de.sentry.io/4512629271363664";

    // Raise when the data collected changes, so existing users see the notice again.
    internal const int NoticeVersion = 1;

    static readonly string[] ProfileRoots = BuildProfileRoots();
    static readonly string? UserName = Safe(Environment.UserName, 3);
    static readonly string? MachineName = Safe(Environment.MachineName, 3);

    internal static string Version { get; } =
        typeof(Telemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(Telemetry).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    internal static string? InstallId { get; private set; }
    internal static bool IsEnabled { get; private set; }

    internal static void Init(string[] args) {
#if DEBUG
        IsEnabled = false;
        return;
#else
        try {
            var settings = AppSettings.Load();
            if (string.IsNullOrWhiteSpace(settings.InstallId)) {
                settings.InstallId = Guid.NewGuid().ToString("N");
                settings.Save();
            }
            InstallId = settings.InstallId;

            SentrySdk.Init(options => {
                options.Dsn = Dsn;
                options.Release = $"desuwa@{Version}";
#if DEBUG
                options.Environment = "development";
#else
                options.Environment = "early-access";
#endif
                // Release Health: one session per launch, marked crashed when a fatal error is captured.
                options.AutoSessionTracking = true;
                options.SendDefaultPii = false;
                options.AttachStacktrace = true;
                options.MaxBreadcrumbs = 50;
                options.IsGlobalModeEnabled = true;
                // CrashReporter owns these two so the crash page can show the same event ID.
                options.DisableAppDomainUnhandledExceptionCapture();
                options.DisableUnobservedTaskExceptionCapture();
                options.AddExceptionFilterForType<OperationCanceledException>();
                options.SetBeforeSend((evt, _) => Scrub(evt));
            });

            IsEnabled = SentrySdk.IsEnabled;
            if (!IsEnabled)
                return;

            SentrySdk.ConfigureScope(scope => {
                scope.User = new SentryUser { Id = InstallId };
                scope.SetTag("os.arch", System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString());
            });

            // The startup point. Sessions give launch counts and crash-free rate; the breadcrumb
            // rides along with any later event so a crash shows how the app was started.
            SentrySdk.AddBreadcrumb("Desuwa started", "app.lifecycle", "info",
                new Dictionary<string, string> {
                    ["version"] = Version,
                    ["os"] = Environment.OSVersion.VersionString,
                    ["silent"] = Array.Exists(args, a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)).ToString()
                });
        } catch (Exception ex) {
            // Telemetry is optional infrastructure; any failure here must not block startup.
            AppLogging.CreateLogger("Telemetry").LogWarning(ex, "Telemetry init failed.");
            IsEnabled = false;
        }
#endif
    }

    internal static void Shutdown() {
        if (!IsEnabled)
            return;
        try {
            // Ends the session as a normal exit and flushes the queue.
            SentrySdk.Close();
        } catch (Exception ex) {
            AppLogging.CreateLogger("Telemetry").LogWarning(ex, "Telemetry shutdown failed.");
        }
        IsEnabled = false;
    }

    internal static void Breadcrumb(string message, string category) {
        if (IsEnabled)
            SentrySdk.AddBreadcrumb(Scrub(message), category);
    }

    // Returns the Sentry event ID, or null when telemetry is unavailable.
    internal static string? Capture(Exception exception, string mechanism, bool fatal) {
        if (!IsEnabled)
            return null;
        try {
            exception.SetSentryMechanism(mechanism, handled: !fatal, terminal: fatal);
            var id = SentrySdk.CaptureException(exception);
            if (fatal) {
                SentrySdk.EndSession(SessionEndStatus.Crashed);
                SentrySdk.FlushAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            return id == SentryId.Empty ? null : id.ToString();
        } catch (Exception ex) {
            AppLogging.CreateLogger("Telemetry").LogWarning(ex, "Telemetry capture failed.");
            return null;
        }
    }

    // Diagnostics page: a handled, clearly labelled event.
    internal static string? CaptureTest() {
        if (!IsEnabled)
            return null;
        try {
            var id = SentrySdk.CaptureException(new InvalidOperationException("Desuwa diagnostics: manual test event"),
                scope => scope.SetTag("test", "manual"));
            SentrySdk.FlushAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            return id == SentryId.Empty ? null : id.ToString();
        } catch (Exception ex) {
            AppLogging.CreateLogger("Telemetry").LogWarning(ex, "Telemetry test failed.");
            return null;
        }
    }

    // User names and install folders routinely appear in exception messages and stack frames.
    internal static string Scrub(string? text) => ScrubOrNull(text) ?? string.Empty;

    static string? ScrubOrNull(string? text) {
        if (string.IsNullOrEmpty(text))
            return text;
        foreach (var root in ProfileRoots)
            text = text.Replace(root, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (UserName != null)
            text = text.Replace(UserName, "<user>", StringComparison.OrdinalIgnoreCase);
        if (MachineName != null)
            text = text.Replace(MachineName, "<machine>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    static SentryEvent Scrub(SentryEvent evt) {
        evt.ServerName = null;
        if (evt.Message is { } message) {
            message.Message = ScrubOrNull(message.Message);
            message.Formatted = ScrubOrNull(message.Formatted);
        }
        if (evt.SentryExceptions is { } exceptions) {
            foreach (var exception in exceptions) {
                exception.Value = ScrubOrNull(exception.Value);
                if (exception.Stacktrace?.Frames is not { } frames)
                    continue;
                foreach (var frame in frames) {
                    frame.FileName = ScrubOrNull(frame.FileName);
                    frame.AbsolutePath = ScrubOrNull(frame.AbsolutePath);
                }
            }
        }
        return evt;
    }

    static string[] BuildProfileRoots() {
        var roots = new List<string>();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) {
            roots.Add(profile);
            roots.Add(profile.Replace('\\', '/'));
        }
        return [.. roots];
    }

    // A one or two letter user name would corrupt unrelated text when replaced.
    static string? Safe(string? value, int minimumLength) =>
        value is { } text && text.Length >= minimumLength ? text : null;
}
