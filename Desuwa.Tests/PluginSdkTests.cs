using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Tests;

[Element("sdk-test-elem", "SDK 测试组件", "测试")]
public sealed partial class SdkTestElement : Element {
    [ModelProperty("title", "标题")]
    public partial string Title { get; set; } = "hello";
}

public sealed class PluginSdkTests {
    [Theory]
    [InlineData(0, 1, 70, true, 70, false)]
    [InlineData(1, 8, 35, false, 35, true)]
    [InlineData(1, 1, 100, false, 100, false)]
    [InlineData(1, 128, 50, false, null, false)]
    [InlineData(255, 255, 255, null, null, false)]
    [InlineData(0, 1, 255, true, null, false)]
    public void SupplyIsIndependentOfChargeAndLevel(byte line, byte flags, byte percent,
        bool? onBattery, int? level, bool charging) {
        var power = SystemPower.FromStatus(line, flags, percent);
        Assert.Equal(onBattery, power.IsOnBattery);
        Assert.Equal(level, power.BatteryPercent);
        Assert.Equal(charging, power.IsCharging);
    }

    sealed class GoodPlugin(string id, Action<PluginEnvironment>? onRegister = null) : IPlugin {
        public string Id => id;
        public void Register(PluginBuilder builder) {
            onRegister?.Invoke(builder.Environment);
            if (id == "sample.good")
                builder.Element<SdkTestElement, Avalonia.Controls.Border>();
        }
    }

    sealed class BrokenPlugin(string id) : IPlugin {
        public string Id => id;
        public void Register(PluginBuilder builder) {
            builder.Element<SdkTestElement, Avalonia.Controls.Border>();
            throw new InvalidOperationException("Simulated plugin crash during Register().");
        }
    }

    [Fact]
    public void PluginManifest_RoundtripsJsonAndRejectsUnsafeFields() {
        var manifest = new PluginManifest {
            Id = "acme.clock",
            Name = "Acme Clock",
            Version = "1.2.3-beta.1",
            Author = "Acme",
            Description = "Sample external plugin",
            EntryAssembly = "Acme.Clock.dll",
            EntryType = "Acme.Clock.ClockPlugin",
            MinApiVersion = "1.0.0",
            Dependencies = ["desuwa.core"]
        };

        var json = manifest.ToJson();
        var parsed = PluginManifest.Parse(json);

        Assert.Equal("acme.clock", parsed.Id);
        Assert.Equal("Acme Clock", parsed.Name);
        Assert.Equal("1.2.3-beta.1", parsed.Version);
        Assert.Equal("Acme.Clock.dll", parsed.EntryAssembly);
        Assert.Equal(new Version(1, 0, 0), parsed.ParsedMinApiVersion);
        Assert.Equal(["desuwa.core"], parsed.Dependencies);

        Assert.Throws<ArgumentException>(() => (manifest with { Id = "bad:id" }).Validate());
        Assert.Throws<ArgumentException>(() => (manifest with { Version = "not-a-version" }).Validate());
        Assert.Throws<ArgumentException>(() => (manifest with { EntryAssembly = "../evil.dll" }).Validate());
        Assert.Throws<ArgumentException>(() => (manifest with { EntryAssembly = "sub/evil.dll" }).Validate());
        Assert.Throws<ArgumentException>(() => (manifest with { Dependencies = ["acme.clock"] }).Validate());
        Assert.Throws<ArgumentException>(() => (manifest with { Dependencies = ["desuwa.core", "desuwa.core"] }).Validate());
    }

    sealed class InvalidIdentity : IPlugin {
        public string Id => throw new InvalidOperationException("identity unavailable");
        public void Register(PluginBuilder builder) => throw new NotSupportedException();
    }

    [Fact]
    public void InvalidIdentityCannotBecomeAPluginDirectory() {
        var loader = new PluginLoader();
        var manifest = PluginManifest.ForBuiltIn("test.plugin");
        foreach (var id in new[] { "a/b", "a\\b", ".bad", "bad.", "a..b", "Lpt1.txt", "CON", "a b", new string('a', 129) })
            Assert.Throws<ArgumentException>(() => (manifest with { Id = id }).Validate());
        Assert.Equal(typeof(InvalidIdentity).FullName, loader.TryLoad(new InvalidIdentity()).PluginId);
        Assert.Equal(manifest.Id, loader.TryLoad(new InvalidIdentity(), manifest).PluginId);
        Assert.Equal(manifest.Id, loader.TryLoad(new GoodPlugin("other"), manifest).PluginId);
        Assert.All(loader.Results, result => Assert.Equal(PluginLoadStatus.Failed, result.Status));
    }

    [Fact]
    public void DiscoveryPreservesConflictsAndSkipsBlockedConstructors() {
        using var temp = new TempPlugins();
        var root = temp.Root;
        string Add(string folder, string id, params string[] deps) {
            var dir = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            File.WriteAllText(Path.Combine(dir, "plugin.json"), (PluginManifest.ForBuiltIn(id) with { Dependencies = deps }).ToJson());
            return dir;
        }
        var first = Add("one", "sample.same");
        var second = Add("two", "sample.Same");
        Add("reserved", "sample.host");
        Add("broken", "broken");
        Add("child", "child", "broken");
        var loader = new PluginLoader();
        loader.Load(new GoodPlugin("sample.host"));
        var attempts = new List<string>();
        var result = loader.LoadDiscovered(PluginLoader.Discover(root), beforeLoad: c => attempts.Add(c.Manifest.Id));
        Assert.Equal(["broken"], attempts);
        Assert.Equal(3, result.Count(x => x.Status == PluginLoadStatus.Conflict));
        Assert.Contains(result, x => x.PluginDirectory == first && x.Status == PluginLoadStatus.Conflict);
        Assert.Contains(result, x => x.PluginDirectory == second && x.Status == PluginLoadStatus.Conflict);
        Assert.Contains(result, x => x.PluginId == "child" && x.Error!.Contains("broken"));
        var dev = PluginLoader.Discover(root, [first, first, second]);
        var safe = loader.LoadDiscovered(dev, safeMode: true, beforeLoad: _ => throw new InvalidOperationException());
        Assert.Equal(2, safe.Count(x => x.IsDevOverride && x.Status == PluginLoadStatus.Conflict));
        Assert.Equal(2, safe.Count(x => x.Status == PluginLoadStatus.SafeMode));
        Assert.Null(loader.Registry.Find("broken:sdk-test-elem"));
    }

    sealed class TempPlugins : IDisposable {
        public string Root { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Root, true);
    }
    [Fact]
    public void PluginApiVersion_ChecksCompatibility() {
        Assert.True(PluginApiVersion.IsCompatible(null, out _));
        Assert.True(PluginApiVersion.IsCompatible(PluginApiVersion.Current, out _));
        Assert.False(PluginApiVersion.IsCompatible(new Version(PluginApiVersion.Current.Major + 1, 0, 0), out var majorReason));
        Assert.NotNull(majorReason);
        Assert.False(PluginApiVersion.IsCompatible(new Version(PluginApiVersion.Current.Major, PluginApiVersion.Current.Minor + 1, 0), out var minorReason));
        Assert.NotNull(minorReason);
    }

    [Fact]
    public void PluginEnvironment_ResolvesAssetsSafelyAndCreatesDataDirectoryOnDemand() {
        var root = Path.Combine(Path.GetTempPath(), "desuwa-sdk-test-" + Guid.NewGuid().ToString("N"));
        var pluginDir = Path.Combine(root, "plugins", "acme.demo");
        var dataDir = Path.Combine(root, "data", "acme.demo");
        try {
            Directory.CreateDirectory(pluginDir);
            var env = new PluginEnvironment("acme.demo", dataDir, pluginDirectory: pluginDir);

            var resolved = env.ResolveAssetPath(Path.Combine("shaders", "glow.sksl"));
            Assert.NotNull(resolved);
            Assert.StartsWith(Path.GetFullPath(pluginDir), resolved!, StringComparison.OrdinalIgnoreCase);

            Assert.Throws<ArgumentException>(() => env.ResolveAssetPath("../secret.txt"));
            Assert.Throws<ArgumentException>(() => env.ResolveAssetPath(Path.GetFullPath(root)));

            Assert.False(Directory.Exists(dataDir));
            var created = env.EnsureDataDirectory();
            Assert.True(Directory.Exists(created));
        } finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PluginLoader_TryLoad_IsolatesFailuresAndChecksApiVersionAndDependencies() {
        var dataRoot = Path.Combine(Path.GetTempPath(), "desuwa-loader-test-" + Guid.NewGuid().ToString("N"));
        var loader = new PluginLoader(dataRoot);

        // 1. Broken plugin fails without polluting Registry or crashing host
        var brokenResult = loader.TryLoad(new BrokenPlugin("sample.broken"), PluginManifest.ForBuiltIn("sample.broken"));
        Assert.Equal(PluginLoadStatus.Failed, brokenResult.Status);
        Assert.False(loader.IsLoaded("sample.broken"));
        Assert.Null(loader.Registry.Find("sample.broken:sdk-test-elem"));

        // 2. Incompatible API version is rejected before Register()
        bool registerCalled = false;
        var incompatManifest = new PluginManifest {
            Id = "sample.future",
            Name = "Future",
            Version = "2.0.0",
            MinApiVersion = "99.0.0"
        };
        var incompatResult = loader.TryLoad(new GoodPlugin("sample.future", _ => registerCalled = true), incompatManifest);
        Assert.Equal(PluginLoadStatus.Incompatible, incompatResult.Status);
        Assert.False(registerCalled);

        // 3. Missing dependency fails cleanly
        var depManifest = new PluginManifest {
            Id = "sample.child",
            Name = "Child",
            Version = "1.0.0",
            Dependencies = ["sample.good"]
        };
        var missingDepResult = loader.TryLoad(new GoodPlugin("sample.child"), depManifest);
        Assert.Equal(PluginLoadStatus.Failed, missingDepResult.Status);

        // 4. Good plugin loads cleanly, receives PluginEnvironment, then dependent plugin succeeds
        PluginEnvironment? capturedEnv = null;
        var goodManifest = new PluginManifest {
            Id = "sample.good",
            Name = "Good",
            Version = "1.0.0",
            MinApiVersion = "1.0.0"
        };
        var goodResult = loader.TryLoad(new GoodPlugin("sample.good", env => capturedEnv = env), goodManifest, pluginDirectory: dataRoot);
        Assert.Equal(PluginLoadStatus.Loaded, goodResult.Status);
        Assert.NotNull(capturedEnv);
        Assert.Equal("sample.good", capturedEnv!.PluginId);
        Assert.Equal(Path.GetFullPath(dataRoot), capturedEnv.PluginDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(dataRoot), "sample.good"), capturedEnv.DataDirectory);

        var childResult = loader.TryLoad(new GoodPlugin("sample.child"), depManifest);
        Assert.Equal(PluginLoadStatus.Loaded, childResult.Status);
        Assert.True(loader.IsLoaded("sample.child"));
    }

    [Fact]
    public void OrderByDependencies_ResolvesDagAndReportsMissingOrCycles() {
        var core = new PluginManifest { Id = "p.core", Name = "Core", Version = "1.0.0" };
        var mid = new PluginManifest { Id = "p.mid", Name = "Mid", Version = "1.0.0", Dependencies = ["p.core", "desuwa.core"] };
        var leaf = new PluginManifest { Id = "p.leaf", Name = "Leaf", Version = "1.0.0", Dependencies = ["p.mid"] };
        var orphan = new PluginManifest { Id = "p.orphan", Name = "Orphan", Version = "1.0.0", Dependencies = ["p.missing"] };
        var cycA = new PluginManifest { Id = "p.cycA", Name = "A", Version = "1.0.0", Dependencies = ["p.cycB"] };
        var cycB = new PluginManifest { Id = "p.cycB", Name = "B", Version = "1.0.0", Dependencies = ["p.cycA"] };

        var alreadyLoaded = new HashSet<string>(StringComparer.Ordinal) { "desuwa.core" };
        var ordered = PluginLoader.OrderByDependencies([leaf, mid, core, orphan, cycA, cycB], alreadyLoaded, out var unresolved);

        Assert.Equal(["p.core", "p.mid", "p.leaf"], ordered.Select(m => m.Id));
        Assert.Equal(3, unresolved.Count);
        Assert.Contains(unresolved, u => u.Manifest.Id == "p.orphan" && u.Reason.Contains("p.missing", StringComparison.Ordinal));
        Assert.Contains(unresolved, u => u.Manifest.Id == "p.cycA" && u.Reason.Contains("Circular", StringComparison.Ordinal));
        Assert.Contains(unresolved, u => u.Manifest.Id == "p.cycB" && u.Reason.Contains("Circular", StringComparison.Ordinal));
    }

    sealed class PageTestPlugin(string id, Action<PluginBuilder> register) : IPlugin {
        public string Id => id;
        public void Register(PluginBuilder builder) => register(builder);
    }

    [Fact]
    public void PageRegistration_SortsByPlacementAndOrder_AndRejectsInvalidOrDuplicatePages() {
        var loader = new PluginLoader();
        loader.Load(new PageTestPlugin("p.pages", static b => {
            b.Page<Avalonia.Controls.Border>("footer-late", "后置底部")
                .Placement(PagePlacement.Footer, order: 20);
            b.Page<Avalonia.Controls.Border>("primary-late", "主区二")
                .Placement(PagePlacement.Primary, order: 50);
            b.Page<Avalonia.Controls.Border>("footer-early", "前置底部")
                .Placement(PagePlacement.Footer, order: 10);
            b.Page<Avalonia.Controls.Border>("primary-early", "主区一")
                .Placement(PagePlacement.Primary, order: 10);
        }));

        Assert.Equal(
            ["p.pages:primary-early", "p.pages:primary-late", "p.pages:footer-early", "p.pages:footer-late"],
            loader.Registry.Pages.Select(p => p.Id));

        // Missing content factory fails transactionally
        var missingContent = loader.TryLoad(new PageTestPlugin("p.bad", static b => {
            b.Page("empty", "空页面");
        }));
        Assert.Equal(PluginLoadStatus.Failed, missingContent.Status);
        Assert.Null(loader.Registry.FindPage("p.bad:empty"));
    }

    [Fact]
    public void BothDevelopmentArgumentFormsPreserveOrder() {
        var parsed = App.ParseExternalPluginDirectories(["Desuwa.exe", "--extPlugDir", @"C:\dev\p1", "--silent", @"--extPlugDir=C:\dev\p2"]);
        Assert.Equal([@"C:\dev\p1", @"C:\dev\p2"], parsed);
    }

    sealed class SamplePluginConfig {
        public string Greeting { get; set; } = "hello";
        public int Count { get; set; } = 3;
    }

    [Fact]
    public void PluginEnvironment_ConfigLoadSave_RoundTripsAndHandlesCorruption() {
        var root = Path.Combine(Path.GetTempPath(), "desuwa-cfg-test-" + Guid.NewGuid().ToString("N"));
        try {
            var env = new PluginEnvironment("acme.cfg", Path.Combine(root, "data"));
            var initial = env.LoadConfig<SamplePluginConfig>();
            Assert.Equal("hello", initial.Greeting);
            Assert.Equal(3, initial.Count);

            env.SaveConfig(new SamplePluginConfig { Greeting = "desuwa", Count = 42 });
            var reloaded = env.LoadConfig<SamplePluginConfig>();
            Assert.Equal("desuwa", reloaded.Greeting);
            Assert.Equal(42, reloaded.Count);

            // Corrupt JSON falls back safely to defaults
            File.WriteAllText(Path.Combine(env.DataDirectory, "config.json"), "{not-json");
            var recovered = env.LoadConfig<SamplePluginConfig>();
            Assert.Equal("hello", recovered.Greeting);

            // Path traversal is rejected
            Assert.Throws<ArgumentException>(() => env.LoadConfig<SamplePluginConfig>("../escape.json"));
            Assert.Throws<ArgumentException>(() => env.SaveConfig(initial, Path.Combine(root, "abs.json")));
        } finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SettingsPages_OrderByPlacementAndRegisterViaSettingsPage() {
        var loader = new PluginLoader();
        loader.Load(new PageTestPlugin("p.host", static b => {
            b.SettingsPage<Avalonia.Controls.Border>("about", "关于")
                .Placement(SettingsPagePlacement.Footer, order: 100);
            b.SettingsPage<Avalonia.Controls.Border>("general", "常规")
                .Placement(SettingsPagePlacement.Primary, order: 10);
        }));
        loader.Load(new PageTestPlugin("p.ext", static b => {
            b.SettingsPage<Avalonia.Controls.Border>("settings", "扩展插件")
                .Placement(SettingsPagePlacement.Plugin);
        }), new PluginManifest { Id = "p.ext", Name = "扩展插件", Version = "1.0.0" });

        Assert.Equal(
            ["p.host:general", "p.ext:settings", "p.host:about"],
            loader.Registry.SettingsPages.Select(p => p.Id));
        Assert.Equal("扩展插件", loader.Registry.FindSettingsPage("p.ext:settings")!.Title);
        Assert.NotNull(loader.Registry.FindEnvironment("p.ext"));
    }

    sealed class TrackingHostedService(List<string> events, string name, bool failOnStart = false) : IPluginHostedService {
        public CancellationToken Token { get; private set; }
        public void Start(IServiceProvider services, CancellationToken lifetime) {
            if (failOnStart) throw new InvalidOperationException("boom");
            Token = lifetime;
            events.Add($"start:{name}");
        }
        public void Dispose() => events.Add($"dispose:{name}:cancelled={Token.IsCancellationRequested}");
    }

    [Fact]
    public void HostedServices_StartIsolateFailuresAndDisposeInReverseOrder() {
        var events = new List<string>();
        var loader = new PluginLoader();
        loader.Load(new PageTestPlugin("p.bg", b => {
            b.HostedService(_ => new TrackingHostedService(events, "first"));
            b.HostedService(_ => new TrackingHostedService(events, "broken", failOnStart: true));
            b.HostedService(_ => new TrackingHostedService(events, "second"));
        }));

        using var scope = loader.Registry.CreateServiceScope(ServiceScope.Application);
        using (var handle = loader.Registry.StartHostedServices(scope)) {
            Assert.Equal(["start:first", "dispose:broken:cancelled=False", "start:second"], events);
        }
        Assert.Equal(
            ["start:first", "dispose:broken:cancelled=False", "start:second", "dispose:second:cancelled=True", "dispose:first:cancelled=True"],
            events);
    }
}
