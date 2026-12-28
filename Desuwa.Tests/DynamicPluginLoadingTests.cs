using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Desuwa.CorePlugin;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Tests;

public sealed class DynamicPluginLoadingTests {
    [Fact]
    public void ExternalSamplePlugin_LoadsViaAssemblyLoadContext_RoundtripsJson_AndFallsBackToMissingContent() {
        var repoRoot = FindRepoRoot();
        var sampleCsproj = Path.Combine(repoRoot, "samples", "Desuwa.SamplePlugin", "Desuwa.SamplePlugin.csproj");
        Assert.True(File.Exists(sampleCsproj), $"Sample plugin project not found at '{sampleCsproj}'.");

        var tempRoot = Path.Combine(Path.GetTempPath(), "desuwa-dynamic-e2e-" + Guid.NewGuid().ToString("N"));
        var pluginsDir = Path.Combine(tempRoot, "plugins");
        var sampleOutDir = Path.Combine(pluginsDir, "desuwa.sample");
        var buildArtifacts = Path.Combine(tempRoot, "build-artifacts");
        var dataDir = Path.Combine(tempRoot, "plugin-data");

        try {
            Directory.CreateDirectory(sampleOutDir);

            // 1. Build the standalone external sample plugin out-of-tree (without global -o so ProjectReference outputs stay separate)
            var psi = new ProcessStartInfo("dotnet",
                $"build \"{sampleCsproj}\" -c Debug --artifacts-path \"{buildArtifacts}\" -m:1 --nologo -v minimal") {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0, $"Sample plugin build failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");

            var builtPluginDir = Path.Combine(buildArtifacts, "bin", "Desuwa.SamplePlugin", "debug");
            foreach (var file in Directory.GetFiles(builtPluginDir))
                File.Copy(file, Path.Combine(sampleOutDir, Path.GetFileName(file)), overwrite: true);

            Assert.True(File.Exists(Path.Combine(sampleOutDir, "Desuwa.SamplePlugin.dll")));
            Assert.True(File.Exists(Path.Combine(sampleOutDir, PluginManifest.FileName)));
            Assert.False(File.Exists(Path.Combine(sampleOutDir, "Desuwa.Framework.dll")),
                "External plugin output should not duplicate host-shared Desuwa.Framework.dll.");

            // 2. Add fault-injection folders alongside the real plugin
            var badDir = Path.Combine(pluginsDir, "01-bad-manifest");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, PluginManifest.FileName), "{ invalid json");

            var futureDir = Path.Combine(pluginsDir, "02-future-api");
            Directory.CreateDirectory(futureDir);
            File.WriteAllText(Path.Combine(futureDir, PluginManifest.FileName), new PluginManifest {
                Id = "sample.future",
                Name = "Future Plugin",
                Version = "2.0.0",
                MinApiVersion = "99.0.0"
            }.ToJson());

            var disabledDir = Path.Combine(pluginsDir, "03-disabled");
            Directory.CreateDirectory(disabledDir);
            File.WriteAllText(Path.Combine(disabledDir, PluginManifest.FileName), new PluginManifest {
                Id = "sample.disabled",
                Name = "Disabled Plugin",
                Version = "1.0.0",
                MinApiVersion = "1.0.0"
            }.ToJson());

            // 3. Load built-ins + external plugins directory via AssemblyLoadContext
            var loader = new PluginLoader(dataDir);
            loader.Load(new CorePlugin.CorePlugin());
            loader.Load(new MissingContentPlugin());
            loader.Load(new PrefabPlugin());

            var disabled = new HashSet<string>(StringComparer.Ordinal) { "sample.disabled" };
            var results = loader.LoadFromDirectory(pluginsDir, disabled);

            Assert.Contains(results, r => r.PluginId == "01-bad-manifest" && r.Status == PluginLoadStatus.Failed);
            Assert.Contains(results, r => r.PluginId == "sample.future" && r.Status == PluginLoadStatus.Incompatible);
            Assert.Contains(results, r => r.PluginId == "sample.disabled" && r.Status == PluginLoadStatus.Disabled);
            Assert.Contains(results, r => r.PluginId == "desuwa.sample" && r.Status == PluginLoadStatus.Loaded);
            Assert.True(loader.IsLoaded("desuwa.sample"));

            var safe = new PluginLoader(dataDir);
            safe.LoadDiscovered(PluginLoader.Discover(pluginsDir), safeMode: true, beforeLoad: _ => throw new InvalidOperationException());
            Assert.Null(safe.Registry.Find("desuwa.sample:greeting-banner"));
            Assert.Contains(safe.Results, r => r.PluginId == "desuwa.sample" && r.Status == PluginLoadStatus.SafeMode);

            // 4. Verify SG-generated schema, localized enum labels, and driver slots across ALC boundary
            var reg = Assert.IsType<ElementRegistration>(loader.Registry.Find("desuwa.sample:greeting-banner"));
            Assert.NotNull(reg.Catalog);
            Assert.Equal("问候横幅", reg.Catalog!.Name);
            Assert.Equal("示例", reg.Catalog.Category);
            Assert.Equal(["message", "tone", "accent", "opacity"], reg.GetFields().Select(f => f.Id));
            Assert.Equal(["accent", "opacity"], reg.GetDriverSlots().Select(s => s.Id));

            var toneField = reg.GetFields().Single(f => f.Id == "tone");
            Assert.Equal(["柔和", "醒目"], toneField.Choices.Select(c => c.Label));

            // 4b. Verify external plugin contributed a main-window page and settings view
            var samplePage = loader.Registry.FindPage("desuwa.sample:overview");
            Assert.NotNull(samplePage);
            Assert.Equal("示例面板", samplePage!.Title);
            Assert.Equal(PagePlacement.Primary, samplePage.Placement);
            Assert.Equal(120, samplePage.Order);
            Assert.NotNull(loader.Registry.FindPluginSettings("desuwa.sample"));

            // 4c. Verify --extPlugDir overrides an installed plugin with the same ID (without duplicate-ID error)
            var devDir = Path.Combine(tempRoot, "dev-sample");
            Directory.CreateDirectory(devDir);
            foreach (var file in Directory.GetFiles(builtPluginDir))
                File.Copy(file, Path.Combine(devDir, Path.GetFileName(file)), overwrite: true);
            File.WriteAllText(Path.Combine(devDir, PluginManifest.FileName), new PluginManifest {
                Id = "desuwa.sample",
                Name = "Sample Dev Override",
                Version = "9.9.9-dev",
                EntryAssembly = "Desuwa.SamplePlugin.dll",
                MinApiVersion = "1.0.0",
                Dependencies = ["desuwa.core"]
            }.ToJson());

            var devLoader = new PluginLoader(dataDir);
            devLoader.Load(new CorePlugin.CorePlugin());
            devLoader.Load(new MissingContentPlugin());
            devLoader.Load(new PrefabPlugin());
            var devResults = devLoader.LoadFromDirectory(
                pluginsDir,
                disabledPluginIds: new HashSet<string>(StringComparer.Ordinal) { "desuwa.sample" },
                externalPluginDirectories: [devDir]);

            var hidden = Assert.Single(devResults, r => r.PluginId == "desuwa.sample" && !r.IsDevOverride);
            Assert.Equal(PluginLoadStatus.Shadowed, hidden.Status);
            Assert.Equal(sampleOutDir, hidden.PluginDirectory);
            Assert.Equal(PluginManifest.LoadFromDirectory(sampleOutDir).Version, hidden.Manifest!.Version);
            var devSample = Assert.Single(devResults, r => r.PluginId == "desuwa.sample" && r.IsDevOverride);
            Assert.Equal(PluginLoadStatus.Loaded, devSample.Status);
            Assert.True(devSample.IsDevOverride);
            Assert.Equal("9.9.9-dev", devSample.Manifest!.Version);
            Assert.Equal(Path.GetFullPath(devDir), devSample.PluginDirectory);

            // 5. Instantiate, mutate, serialize, and roundtrip the dynamically loaded element
            var element = reg.Create();
            var messageField = reg.GetFields().Single(f => f.Id == "message");
            messageField.WriteObject(element, "Dynamic ALC works!");

            var doc = TestRegistry.CreateDocument(loader.Registry, root => root.Children.Add(element));
            var serializer = new SceneSerializer(loader.Registry);
            var json = serializer.Serialize(doc);
            var roundtripped = serializer.Deserialize(json);
            var rtElement = Assert.Single(((IContainer)roundtripped.Root).Children);
            Assert.Equal(element.GetType(), rtElement.GetType());
            Assert.Equal("Dynamic ALC works!", messageField.ReadObject(rtElement));

            // 6. Deserializing the same scene WITHOUT the external plugin gracefully falls back to MissingElement
            var hostOnly = new PluginLoader(dataDir);
            hostOnly.Load(new CorePlugin.CorePlugin());
            hostOnly.Load(new MissingContentPlugin());
            hostOnly.Load(new PrefabPlugin());

            var hostOnlySerializer = new SceneSerializer(hostOnly.Registry);
            var missingDoc = hostOnlySerializer.Deserialize(json);
            var missingElem = Assert.Single(((IContainer)missingDoc.Root).Children);
            Assert.Equal("MissingElement", missingElem.GetType().Name);
            var preservedJson = Encoding.UTF8.GetString(hostOnlySerializer.Serialize(missingDoc));
            Assert.Contains("desuwa.sample:greeting-banner", preservedJson, StringComparison.Ordinal);
            Assert.Contains("Dynamic ALC works!", preservedJson, StringComparison.Ordinal);
        } finally {
            if (Directory.Exists(tempRoot)) {
                try {
                    Directory.Delete(tempRoot, recursive: true);
                } catch (IOException) {
                    // On Windows, a loaded assembly DLL in the non-collectible ALC stays locked until process exit.
                } catch (UnauthorizedAccessException) {
                    // Same as above.
                }
            }
        }
    }

    static string FindRepoRoot([CallerFilePath] string sourceFile = "") {
        var fromSource = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrEmpty(fromSource)) {
            for (var dir = new DirectoryInfo(fromSource); dir != null; dir = dir.Parent) {
                if (File.Exists(Path.Combine(dir.FullName, "Desuwa.slnx")))
                    return dir.FullName;
            }
        }
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent) {
                if (File.Exists(Path.Combine(dir.FullName, "Desuwa.slnx")))
                    return dir.FullName;
            }
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing Desuwa.slnx.");
    }
}
