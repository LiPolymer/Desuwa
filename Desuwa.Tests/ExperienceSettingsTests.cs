using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;
using Desuwa.Services;
using Desuwa.ViewModels;
using Microsoft.Extensions.Logging;

namespace Desuwa.Tests;

public sealed class ExperienceSettingsTests : IDisposable {
    readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("desuwa-modes-");
    string FilePath => Path.Combine(_dir.FullName, "settings.json");
    public void Dispose() => _dir.Delete(true);

    [Fact]
    public void IndependentModesRoundTripAndReachExistingPluginScopes() {
        File.WriteAllText(FilePath, "{\"ThemeIndex\":2}");
        var settings = AppSettings.Load(FilePath);
        var experience = new ExperienceSettings(settings, FilePath);
        var loader = new PluginLoader(_dir.FullName);
        loader.Load(new HostShellPlugin(loader.LoggerFactory, experience));
        using var app = loader.Registry.CreateServiceScope(ServiceScope.Application);
        using var workspace = loader.Registry.CreateServiceScope(ServiceScope.Workspace, app);
        using var scope = loader.Registry.CreateServiceScope(ServiceScope.Scene, workspace);
        var reader = Assert.IsAssignableFrom<IExperienceSettings>(scope.GetService(typeof(IExperienceSettings)));
        Assert.False(reader.DevMode || reader.PowerMode);
        var changes = new List<string?>();
        reader.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        foreach (var (power, dev) in new[] { (true, false), (true, true), (false, true), (false, false) }) {
            experience.PowerMode = power;
            experience.DevMode = dev;
            var loaded = AppSettings.Load(FilePath);
            Assert.Equal(2, loaded.ThemeIndex);
            Assert.Equal((power, dev), (loaded.PowerMode, loaded.DevMode));
            Assert.Equal((power, dev), (reader.PowerMode, reader.DevMode));
        }
        Assert.Equal(["PowerMode", "DevMode", "PowerMode", "DevMode"], changes);
    }

    [Fact]
    public void DisablingInterfaceAnimationsPreservesWallpaperPlaybackSettings() {
        File.WriteAllText(FilePath, "{\"TargetFps\":30,\"AutoEnableWallpaper\":true}");
        var settings = AppSettings.Load(FilePath);
        var experience = new ExperienceSettings(settings, FilePath);
        Assert.True(experience.InterfaceAnimations);
        experience.InterfaceAnimations = false;
        var saved = AppSettings.Load(FilePath);
        Assert.False(saved.InterfaceAnimations);
        Assert.Equal(30, saved.TargetFps);
        Assert.True(saved.AutoEnableWallpaper);
    }

    [Fact]
    public void WriteFailureRestoresEffectiveMode() {
        var settings = new AppSettings { PowerMode = true };
        var experience = new ExperienceSettings(settings, _dir.FullName);
        experience.DevMode = true;
        Assert.NotNull(experience.SaveError);
        Assert.False(experience.DevMode);
        Assert.True(experience.PowerMode);
    }

    [Fact]
    public void DebugSwitchUpdatesExistingLoggerAndPausedExportWithoutMutingWarnings() {
        var experience = new ExperienceSettings(new AppSettings(), FilePath);
        using var factory = AppLogging.CreateFactory(_dir.FullName, LogLevel.Debug, out var provider, false, false,
            debugEnabled: () => experience.DevMode);
        var logger = factory.CreateLogger("probe");
        var logs = new LogViewModel(provider, experience);
        logs.SetVisible(true);
        experience.PowerMode = true;
        Assert.False(logger.IsEnabled(LogLevel.Debug));
        logger.LogDebug("off");
        experience.DevMode = true;
        Assert.False(logger.IsEnabled(LogLevel.Trace));
        logger.LogDebug("debug-on");
        logger.LogWarning("keep");
        logs.Refresh();
        logs.Level = logs.Levels.IndexOf("调试");
        Assert.Equal("debug-on", Assert.Single(logs.Rows).Message);
        logs.Paused = true;
        experience.DevMode = false;
        logger.LogDebug("off-again");
        Assert.Equal(["debug-on", "keep"], provider.GetRecentEntries().Select(e => e.Message));
        Assert.Equal("keep", Assert.Single(logs.Rows).Message);
        Assert.DoesNotContain("debug-on", logs.CopyText());
        logs.SetVisible(false);
    }

    [Fact]
    public void RegistrationInspectionDoesNotInstantiateServicesOrChangeElementState() {
        var loader = new PluginLoader(_dir.FullName);
        loader.Load(new InspectionPlugin());
        var contract = Assert.Single(loader.Registry.GetPluginServices("inspection"));
        Assert.Equal(typeof(IDisposable), contract.Contract);
        Assert.Equal(ServiceScope.Workspace, contract.Scope);
        Assert.True(contract.Owned);
        var registry = TestRegistry.CreateCore();
        var doc = TestRegistry.CreateDocument(registry);
        var serializer = new SceneSerializer(registry);
        var before = serializer.Serialize(doc);
        string json = serializer.SerializeElement(doc, doc.Root);
        Assert.Equal("desuwa.core", registry[doc.Root].PluginId);
        Assert.Contains(registry[doc.Root].Id, json);
        Assert.Equal(before, serializer.Serialize(doc));
    }

    sealed class InspectionPlugin : IPlugin {
        public string Id => "inspection";
        public void Register(PluginBuilder builder) => builder.Service<IDisposable>(ServiceScope.Workspace,
            () => throw new InvalidOperationException("Inspection must not resolve a service."));
    }

    [Fact]
    public async Task SceneSummary_ExtractsCountsPluginsAndDriversWithoutInstantiatingModels() {
        var registry = TestRegistry.CreateCore();
        var doc = SceneTemplates.Create(SceneTemplate.GradientClock).Document;
        var bytes = new SceneSerializer(registry).Serialize(doc);
        var path = Path.Combine(_dir.FullName, "sample.json");
        File.WriteAllBytes(path, bytes);

        var summary = await SceneSummary.TryReadFileAsync(path, default);
        Assert.NotNull(summary);
        Assert.True(summary.ElementCount >= 2);
        Assert.Contains("desuwa.core", summary.Plugins);
        Assert.Equal(bytes.LongLength, summary.FileSizeBytes);
        Assert.Equal(path, summary.FilePath);
        Assert.Contains($"元素 {summary.ElementCount}", summary.StructureLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SummaryIncludesParameterDriversAndContainerOperationsButNotEmptySlots() {
        File.WriteAllText(FilePath, """
            {"root":{"type":"base:panel","drivers":{"width":[
              {"operation":"mix:group","drivers":{"amount":[{"operation":"signal:beat"}]},
               "stacks":{"body":[{"operation":"math:scale"}]}}
            ],"height":[]}}}
            """);
        var summary = await SceneSummary.TryReadFileAsync(FilePath, default);
        Assert.NotNull(summary);
        Assert.Equal(2, summary.DriverSlotCount);
        Assert.Equal(["base", "math", "mix", "signal"], summary.Plugins);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SceneSummary.TryReadFileAsync(FilePath, new CancellationToken(true)));
        File.WriteAllText(FilePath, """{"root":{"children":[null]}}""");
        Assert.Null(await SceneSummary.TryReadFileAsync(FilePath, default));
    }

    [Fact]
    public void ExperienceRequirement_EvaluatesFlagsAndRegistersOnGizmos() {
        var settings = new AppSettings();
        var exp = new ExperienceSettings(settings, FilePath);

        Assert.True(ExperienceRequirement.None.IsSatisfiedBy(null));
        Assert.False(ExperienceRequirement.PowerMode.IsSatisfiedBy(null));
        Assert.False(ExperienceRequirement.PowerMode.IsSatisfiedBy(exp));
        Assert.False(ExperienceRequirement.DevMode.IsSatisfiedBy(exp));

        exp.PowerMode = true;
        Assert.True(ExperienceRequirement.PowerMode.IsSatisfiedBy(exp));
        Assert.False((ExperienceRequirement.PowerMode | ExperienceRequirement.DevMode).IsSatisfiedBy(exp));

        exp.DevMode = true;
        Assert.True((ExperienceRequirement.PowerMode | ExperienceRequirement.DevMode).IsSatisfiedBy(exp));

        var loader = new PluginLoader(_dir.FullName);
        loader.Load(new GizmoRequirementPlugin());
        var el = Assert.IsType<ElementRegistration>(loader.Registry.Find("gizmo.req:el"));
        Assert.Equal(2, el.Gizmos.Length);
        Assert.Equal(ExperienceRequirement.None, el.Gizmos[0].Requirement);
        Assert.Equal(ExperienceRequirement.PowerMode, el.Gizmos[1].Requirement);
    }

    sealed class DummyGizmoElement : Desuwa.Framework.Elements.Element;
    sealed class DummyGizmo : Desuwa.Framework.Editing.IGizmo<DummyGizmoElement> {
        public void Mount(DummyGizmoElement target, Desuwa.Framework.Editing.GizmoContext context) { }
        public void Unmount() { }
    }
    sealed class GizmoRequirementPlugin : IPlugin {
        public string Id => "gizmo.req";
        public void Register(PluginBuilder builder) {
            builder.Element<DummyGizmoElement>("el")
                .Gizmo<DummyGizmo>(Desuwa.Framework.Editing.GizmoActivation.Selected)
                .Gizmo<DummyGizmo>(Desuwa.Framework.Editing.GizmoActivation.Selected, ExperienceRequirement.PowerMode);
        }
    }
}
