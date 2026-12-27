using System.IO.Compression;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace Desuwa.Tests;

[Element("sdk-test-elem", "SDK 测试组件", "测试")]
public sealed partial class SdkTestElement : Element {
    [ModelProperty("title", "标题")]
    public partial string Title { get; set; } = "hello";
}

public sealed class PluginSdkTests {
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
    public void PendingUninstallAndZipInstallAndExtPlugDirArgParsing_WorkCleanly() {
        var root = Path.Combine(Path.GetTempPath(), "desuwa-pkg-test-" + Guid.NewGuid().ToString("N"));
        var pluginsDir = Path.Combine(root, "plugins");
        var zipPath = Path.Combine(root, "sample.zip");
        try {
            Directory.CreateDirectory(pluginsDir);

            // 1. Create a plugin zip with a nested root folder
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create)) {
                var mfEntry = zip.CreateEntry("my-plugin/plugin.json");
                using (var w = new StreamWriter(mfEntry.Open())) {
                    w.Write(new PluginManifest {
                        Id = "acme.zipped",
                        Name = "Zipped Plugin",
                        Version = "1.0.0",
                        Url = "https://example.com"
                    }.ToJson());
                }
                var readmeEntry = zip.CreateEntry("my-plugin/README.md");
                using (var w = new StreamWriter(readmeEntry.Open()))
                    w.Write("# Hello");
            }

            var preview = PluginLoader.ReadManifestFromZip(zipPath);
            Assert.Equal("acme.zipped", preview.Id);

            var installed = PluginLoader.InstallFromZip(zipPath, pluginsDir);
            Assert.Equal("acme.zipped", installed.Id);
            var installedDir = Path.Combine(pluginsDir, "acme.zipped");
            Assert.True(File.Exists(Path.Combine(installedDir, "plugin.json")));
            Assert.True(File.Exists(Path.Combine(installedDir, "README.md")));

            // 2. Mark for deferred uninstall and process on next startup
            Assert.False(PluginLoader.IsMarkedForUninstall(installedDir));
            PluginLoader.SetMarkedForUninstall(installedDir, true);
            Assert.True(PluginLoader.IsMarkedForUninstall(installedDir));

            int removed = PluginLoader.ProcessPendingUninstalls(pluginsDir);
            Assert.Equal(1, removed);
            Assert.False(Directory.Exists(installedDir));

            // 3. Parse --extPlugDir CLI arguments
            var parsed = App.ParseExternalPluginDirectories(["Desuwa.exe", "--extPlugDir", @"C:\dev\p1", "--silent", @"--extPlugDir=C:\dev\p2"]);
            Assert.Equal([@"C:\dev\p1", @"C:\dev\p2"], parsed);
        } finally {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
