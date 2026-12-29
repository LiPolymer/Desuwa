using Avalonia.Logging;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Desuwa.Tests;

public sealed class AppLoggerTests {
    [Fact]
    public void RollingFileLoggerProvider_RollsDaily_PrunesOldFiles_AndRespectsMinLevel() {
        var dir = Path.Combine(Path.GetTempPath(), "desuwa-log-test-" + Guid.NewGuid().ToString("N"));
        try {
            var now = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.FromHours(8));
            using (var factory = AppLogging.CreateFactory(
                dir,
                LogLevel.Information,
                out var fileProvider,
                includeConsole: false,
                includeDebugSink: false,
                retainedFiles: 2,
                ringCapacity: 16,
                clock: () => now)) {
                var log = factory.CreateLogger("TestCat");

                log.LogDebug("ignored-debug");
                log.LogInformation("day1-info");

                now = now.AddDays(1);
                log.LogWarning("day2-warn");

                now = now.AddDays(1);
                log.LogError(new InvalidOperationException("boom"), "day3-err");
                fileProvider.Flush();

                var recent = fileProvider.GetRecentEntries();
                Assert.Equal(3, recent.Count);
                Assert.Equal(["day1-info", "day2-warn", "day3-err"], recent.Select(e => e.Message));
            }

            var files = Directory.GetFiles(dir, "desuwa-*.log").Select(f => Path.GetFileName(f)).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "desuwa-20261227.log", "desuwa-20261228.log" }, files);

            var day3Text = File.ReadAllText(Path.Combine(dir, "desuwa-20261228.log"));
            Assert.Contains("[ERR] [TestCat] day3-err", day3Text, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException: boom", day3Text, StringComparison.Ordinal);
        } finally {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PluginLoader_ProvidesScopedLoggerToPluginsAndLogsLoadOutcome() {
        var dir = Path.Combine(Path.GetTempPath(), "desuwa-plugin-log-test-" + Guid.NewGuid().ToString("N"));
        try {
            using var factory = AppLogging.CreateFactory(dir, LogLevel.Information, out var fileProvider, includeConsole: false, includeDebugSink: false);
            var loader = new PluginLoader(Path.Combine(dir, "data"), factory);
            loader.Load(new LoggingPlugin());
            fileProvider.Flush();

            var entries = fileProvider.GetRecentEntries();
            Assert.Contains(entries, e => e.Category == "plugin:acme.logger" && e.Message == "Plugin registering.");
            Assert.Contains(entries, e => e.Category == "plugin:acme.logger.sub" && e.Message == "Sub-logger ready.");
            Assert.Contains(entries, e => e.Category == "PluginLoader" && e.Message.Contains("acme.logger", StringComparison.Ordinal));
        } finally {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void BorrowedFactorySurvivesScopeDisposalAndReportsDiscoveryErrors() {
        var root = Directory.CreateTempSubdirectory();
        try {
            using var factory = AppLogging.CreateFactory(root.FullName, LogLevel.Information, out var provider, false, false);
            var loader = new PluginLoader(root.FullName, factory);
            loader.Load(new HostShellPlugin(factory, new AppSettings().Experience));
            using (var standalone = loader.Registry.CreateServiceScope(ServiceScope.Application))
                Assert.Same(factory, standalone.GetService(typeof(ILoggerFactory)));
            var path = root.CreateSubdirectory("broken").FullName;
            File.WriteAllText(Path.Combine(path, "plugin.json"), "{");
            loader.LoadFromDirectory(root.FullName);
            var failure = Assert.Single(provider.GetRecentEntries(), entry => entry.Level == LogLevel.Error);
            Assert.Contains(path, failure.Message);
        } finally { root.Delete(true); }
    }

    [Fact]
    public void ViewerFiltersByPluginIdentityIncludingLoaderAndSubcategoriesAndFreezesWhilePaused() {
        var root = Directory.CreateTempSubdirectory();
        try {
            using var factory = AppLogging.CreateFactory(root.FullName, LogLevel.Information, out var provider, false, false, ringCapacity: 16);
            var loader = new PluginLoader(root.FullName, factory);
            loader.Load(new LoggingPlugin());
            var model = new LogViewModel(provider, new AppSettings().Experience);
            model.ShowPlugin("acme.logger");
            model.SetVisible(true);
            Assert.Equal(3, model.Rows.Count);
            model.Paused = true;
            var other = new PluginEnvironment("acme.logger.sub", root.FullName, loggerFactory: factory);
            other.Logger.LogError("unrelated");
            var log = new PluginEnvironment("acme.logger", root.FullName, loggerFactory: factory).CreateLogger("network");
            using (log.BeginScope("scene {Scene}", "wallpaper"))
                log.LogWarning(new IOException("offline"), "Download {File}", "image");
            model.Refresh();
            Assert.Equal(3, model.Rows.Count);
            model.Paused = false;
            Assert.Equal(4, model.Rows.Count);
            model.Search = "OFFLINE";
            var row = Assert.Single(model.Rows);
            Assert.Contains("Scene=wallpaper", row.Context);
            Assert.Contains("File=image", row.Context);
            Assert.Contains("IOException: offline", model.CopyText());
            model.Level = model.Levels.IndexOf("错误");
            Assert.Empty(model.Rows);
            model.Source = model.Sources[0];
            model.Search = "";
            Assert.Equal("unrelated", Assert.Single(model.Rows).Message);
            model.Level = 0;
            model.SetVisible(false);
            for (int i = 0; i < 20; i++) log.LogInformation("message {Index}", i);
            model.Refresh();
            Assert.Equal(5, model.Rows.Count);
            model.SetVisible(true);
            Assert.Equal(16, model.Rows.Count);
            Assert.Equal("message 4", model.Rows[0].Message);
            Assert.Equal("message 19", model.Rows[^1].Message);
            model.SetVisible(false);
        } finally { root.Delete(true); }
    }

    [Fact]
    public void ExportRemovesLocalPathsAndCredentialsWithoutLosingOtherLines() {
        var text = LogViewModel.Scrub("at D:\\Private folder\\scene.json\nAuthorization: Bearer abc123\nhttps://example.org/?token=abcdef\n{\"password\":\"hide-me\"}\nother line");
        Assert.DoesNotContain("Private folder", text);
        Assert.DoesNotContain("abc123", text);
        Assert.DoesNotContain("abcdef", text);
        Assert.DoesNotContain("hide-me", text);
        Assert.Contains("https://example.org/", text);
        Assert.Contains("other line", text);
    }

    sealed class LoggingPlugin : IPlugin {
        public string Id => "acme.logger";
        public void Register(PluginBuilder builder) {
            builder.Environment.Logger.LogInformation("Plugin registering.");
            builder.Environment.CreateLogger("sub").LogInformation("Sub-logger ready.");
        }
    }

    [Fact]
    public void DesuwaConsoleFormatter_FormatsCategoryScopesAndException() {
        var formatter = new DesuwaConsoleFormatter();
        using var writer = new StringWriter();
        var entry = new LogEntry<string>(
            LogLevel.Warning,
            "Desuwa.Services.DesktopService",
            default,
            "Monitor detached",
            new InvalidOperationException("lost"),
            static (s, _) => s);

        formatter.Write(entry, scopeProvider: null, writer);
        var output = writer.ToString();

        Assert.Contains("WRN", output, StringComparison.Ordinal);
        Assert.Contains("DesktopService", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Desuwa.Services.DesktopService", output, StringComparison.Ordinal);
        Assert.Contains("Monitor detached", output, StringComparison.Ordinal);
        Assert.Contains("    System.InvalidOperationException: lost", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AvaloniaLoggingSink_BridgesWarningsToAppLogging() {
        var dir = Path.Combine(Path.GetTempPath(), "desuwa-avalonia-log-test-" + Guid.NewGuid().ToString("N"));
        try {
            using var factory = AppLogging.CreateFactory(dir, LogLevel.Warning, out var fileProvider, includeConsole: false, includeDebugSink: false);
            AppLogging.SetGlobalFactory(factory);
            try {
                var sink = new AvaloniaLoggingSink(LogEventLevel.Warning);
                Assert.False(sink.IsEnabled(LogEventLevel.Information, "Binding"));
                Assert.True(sink.IsEnabled(LogEventLevel.Warning, "Binding"));

                sink.Log(LogEventLevel.Warning, "Binding", null, "Could not bind {Property} on {Target}", "Text", "TitleBlock");
                fileProvider.Flush();

                var entries = fileProvider.GetRecentEntries();
                Assert.Contains(entries, e =>
                    e.Category == "Avalonia" &&
                    e.Level == LogLevel.Warning &&
                    e.Message.Contains("[Binding] Could not bind 'Text' on 'TitleBlock'", StringComparison.Ordinal));
            } finally {
                AppLogging.ResetGlobalFactory();
            }
        } finally {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
