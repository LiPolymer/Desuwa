using Desuwa.Framework.Logging;
using Desuwa.Framework.Plugins;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class AppLoggerTests {
    sealed class LoggingPlugin : IPlugin {
        public string Id => "acme.logger";
        public void Register(PluginBuilder builder) {
            builder.Environment.Logger.Info("Plugin registering.");
            builder.Environment.CreateLogger("worker").Warn("Worker warning.");
        }
    }

    [Fact]
    public void AppLoggerFactory_RotatesDaily_PrunesOldFiles_RespectsMinLevel_AndBuffersRecentEntries() {
        var dir = Path.Combine(Path.GetTempPath(), "desuwa-log-test-" + Guid.NewGuid().ToString("N"));
        try {
            var now = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.FromHours(8));
            using (var factory = new AppLoggerFactory(dir, minimumLevel: LogLevel.Information, retainedFiles: 2, ringCapacity: 16, clock: () => now)) {
                var log = factory.CreateLogger("TestCat");
                log.Debug("filtered out");
                log.Info("day1-info");

                now = now.AddDays(1);
                log.Warn("day2-warn");

                now = now.AddDays(1);
                log.Error("day3-err", new InvalidOperationException("boom"));
                factory.Flush();

                var recent = factory.GetRecentEntries();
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
            using var factory = new AppLoggerFactory(dir, minimumLevel: LogLevel.Information);
            var loader = new PluginLoader(Path.Combine(dir, "data"), factory);
            loader.Load(new LoggingPlugin());
            factory.Flush();

            var entries = factory.GetRecentEntries();
            Assert.Contains(entries, e => e.Category == "plugin:acme.logger" && e.Message == "Plugin registering.");
            Assert.Contains(entries, e => e.Category == "plugin:acme.logger.worker" && e.Level == LogLevel.Warning);
            Assert.Contains(entries, e => e.Category == "PluginLoader" && e.Message.Contains("acme.logger", StringComparison.Ordinal));
        } finally {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
