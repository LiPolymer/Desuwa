using System.Text.Json;
using Desuwa.Framework.Plugins;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class PluginStartupTests : IDisposable {
    readonly string _root = Directory.CreateTempSubdirectory("desuwa-boot-").FullName;
    string Marker => Path.Combine(_root, "plugin-state", "startup.json");
    PluginStartup Boot(params string[] args) => new(_root, new PluginLoader(_root), new AppSettings(), args);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteBootAsksUnlessSilentOrExplicitlySafe(bool damaged) {
        Directory.CreateDirectory(Path.GetDirectoryName(Marker)!);
        string data = damaged ? "{" : JsonSerializer.Serialize(new PluginBootRecord("Loading", "sample", "2.0", []));
        File.WriteAllText(Marker, data);
        using (var prompt = Boot()) {
            Assert.Equal(PluginBootMode.Prompt, await prompt.DecideAsync());
            Assert.Equal(damaged ? "未知阶段" : "Loading", prompt.Previous!.Stage);
        }
        Assert.Equal(data, File.ReadAllText(Marker));
        using (var silent = Boot("--silent")) Assert.Equal(PluginBootMode.Safe, await silent.DecideAsync());
        using var safe = Boot("--safe-mode", "--extPlugDir", "example one", "--extPlugDir=second");
        Assert.Equal(PluginBootMode.Safe, await safe.DecideAsync());
        safe.Start(PluginBootMode.Safe);
        Assert.Equal(data, File.ReadAllText(Marker));
        safe.CompleteBoot();
        Assert.False(File.Exists(Marker));
        Assert.Equal("SafeMode", safe.Progress!.Stage);
        Assert.Equal(["--restart-from", Environment.ProcessId.ToString(), "--extPlugDir=example one", "--extPlugDir=second"], safe.RestartArguments);
    }

    [Fact]
    public async Task OnlyOwnerMayAdvanceBootAndACompletedBootDoesNotPrompt() {
        using (var first = Boot("--silent", "--restart-from", "bad")) {
            Assert.Equal(PluginBootMode.Normal, await first.DecideAsync());
            first.Start(PluginBootMode.Normal);
            first.Stage("Navigation");
            using var other = Boot("--safe-mode");
            Assert.Equal(PluginBootMode.Busy, await other.DecideAsync());
            Assert.Contains("Navigation", File.ReadAllText(Marker));
        }
        using (var retry = Boot()) {
            Assert.Equal(PluginBootMode.Prompt, await retry.DecideAsync());
            retry.Start(PluginBootMode.Normal);
            retry.CompleteBoot();
            Assert.Equal("Ready", retry.Progress!.Stage);
        }
        using var clean = Boot();
        Assert.Equal(PluginBootMode.Normal, await clean.DecideAsync());
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task UnwritableStateCannotStartExternalCode() {
        File.WriteAllText(Path.Combine(_root, "plugin-state"), "occupied");
        using var boot = Boot();
        Assert.Equal(PluginBootMode.Safe, await boot.DecideAsync());
        boot.Start(PluginBootMode.Safe);
        Assert.True(boot.SafeMode);
        Assert.True(boot.Store.ReadOnly);
        Assert.NotEmpty(boot.Store.Notices);
        boot.CompleteBoot();
    }

    [Fact]
    public void CrashReportShowsPluginStageAndAcceptsOldRecords() {
        var old = new CrashRecord("1", DateTimeOffset.Now, "source", true, null, "failure", "message", "details");
        var file = Path.Combine(_root, "report.json");
        File.WriteAllText(file, JsonSerializer.Serialize(old, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        Assert.Contains("details", CrashReporter.Read(file)!.ToReportText());
        File.WriteAllText(file, JsonSerializer.Serialize(old with { Plugins = new("Loading", "target", "2.0", ["sample@1.0"]) }));
        string text = CrashReporter.Read(file)!.ToReportText();
        Assert.Contains("Loading target 2.0", text);
        Assert.Contains("sample@1.0", text);
    }
}
