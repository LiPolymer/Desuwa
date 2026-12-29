using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Desuwa.Framework.Plugins;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class PluginInstallStoreArchiveTests : IDisposable {
    static readonly PluginManifest Package = new() { Id = "sample.clock", Name = "Clock", Version = "2.0.0" };
    readonly string _root = Directory.CreateTempSubdirectory("Desuwa-archive-").FullName;
    readonly PluginInstallStore _store;
    readonly string _active;
    readonly PluginDiscovery _discovery;
    string ZipPath => Path.Combine(_root, "clock.zip");

    public PluginInstallStoreArchiveTests() {
        _store = new PluginInstallStore(_root);
        var plugins = Path.Combine(_root, "plugins");
        _active = Directory.CreateDirectory(Path.Combine(plugins, Package.Id)).FullName;
        File.WriteAllText(Path.Combine(_active, "plugin.json"), (Package with { Version = "1.0.0" }).ToJson());
        File.WriteAllText(Path.Combine(_active, "clock.dll"), "old");
        _discovery = PluginLoader.Discover(plugins);
    }

    public void Dispose() => Directory.Delete(_root, true);

    void Pack(params (string Name, string Data)[] files) {
        using var stream = File.Create(ZipPath);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, data) in files) {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            using var output = entry.Open();
            output.Write(Encoding.UTF8.GetBytes(data));
        }
    }

    Task<PluginChange> Stage(CancellationToken token = default) =>
        _store.StageAsync(ZipPath, Package, _discovery, [], token);

    void AssertActiveUnchanged() {
        Assert.Equal("1.0.0", PluginManifest.LoadFromDirectory(_active).Version);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_active, "clock.dll")));
        Assert.Equal(["clock.dll", "plugin.json"], Directory.GetFileSystemEntries(_active).Select(Path.GetFileName).Order());
    }

    async Task AssertInvalid() {
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.InspectAsync(ZipPath, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Stage());
        Assert.Empty(_store.ReadChanges());
        AssertActiveUnchanged();
    }

    [Theory]
    [InlineData("", null, "clock.dll")]
    [InlineData("wrap/", "clock.dll", "clock.dll")]
    [InlineData("wrap/", null, "sample.clock.dll")]
    public async Task StagesOnlyConfirmedCopyWithResolvedEntry(string prefix, string? entry, string dll) {
        var manifest = Package with { EntryAssembly = entry };
        Pack((prefix + "plugin.json", "\uFEFF" + manifest.ToJson()), (prefix + dll, "new"),
            (prefix + "docs/readme.txt", "guide"), (prefix + "docs/", ""), (prefix + "empty/", ""));
        if (prefix.Length > 0) {
            using var archive = ZipFile.Open(ZipPath, ZipArchiveMode.Update);
            archive.CreateEntry(prefix);
            archive.CreateEntry(prefix + "support.dll");
        }
        var copy = await _store.CopyPackageAsync(ZipPath, default);
        try {
            var confirmed = await _store.InspectAsync(copy, default);
            Assert.Equal(manifest.ToJson(), confirmed.ToJson());
            File.Delete(ZipPath);
            var change = await _store.StageAsync(copy, confirmed, _discovery, [], default);
            Assert.Equal(PluginChangeKind.Update, change.Kind);
            Assert.Equal(PluginChangePhase.Pending, change.Phase);
            var staged = Path.Combine(_root, "plugin-state", "changes", change.Key.ToString("N"), "new");
            Assert.Equal("new", File.ReadAllText(Path.Combine(staged, dll)));
            Assert.Equal("guide", File.ReadAllText(Path.Combine(staged, "docs", "readme.txt")));
            Assert.True(Directory.Exists(Path.Combine(staged, "empty")));
            AssertActiveUnchanged();
        } finally {
            File.Delete(copy);
        }
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("dir\\escape")]
    [InlineData("/absolute")]
    [InlineData("dir//empty")]
    [InlineData("dir/./x")]
    [InlineData("clock.dll:stream")]
    [InlineData("CLOCK.DLL")]
    [InlineData("clock.DLL/child")]
    [InlineData("nested/plugin.json")]
    [InlineData("dir/.Uninstall")]
    [InlineData(".uninstall")]
    [InlineData("COM1.txt")]
    [InlineData("dir./x")]
    [InlineData("dir /x")]
    [InlineData("folder/")]
    public async Task RejectsUnsafeOrConflictingEntries(string name) {
        Pack(("plugin.json", Package.ToJson()), (name, "bad"), ("clock.dll", "new"));
        await AssertInvalid();
    }

    [Fact]
    public async Task RejectsMissingAmbiguousAndInvalidMetadata() {
        Pack(("clock.dll", "new"));
        await AssertInvalid();
        Pack(("plugin.json", Package.ToJson()), ("README.md", "not an assembly"));
        await AssertInvalid();
        Pack(("plugin.json", Package.ToJson()), ("nested/clock.dll", "new"));
        await AssertInvalid();
        Pack(("plugin.json", Package.ToJson()), ("a.dll", "new"), ("b.dll", "new"));
        await AssertInvalid();
        Pack(("wrap/plugin.json", Package.ToJson()), ("wrap/clock.dll", "new"), ("outside", "bad"));
        await AssertInvalid();
        Pack(("wrap/sub/plugin.json", Package.ToJson()), ("wrap/sub/clock.dll", "new"));
        await AssertInvalid();
        foreach (var json in new[] { "{", Package.ToJson().Replace(Package.Id, "../bad"),
            (Package with { EntryAssembly = "missing.dll" }).ToJson(),
            (Package with { MinApiVersion = "999.0" }).ToJson(),
            Package.ToJson().PadRight(1024 * 1024 + 1) }) {
            Pack(("plugin.json", json), ("clock.dll", "new"));
            await AssertInvalid();
        }
    }

    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))]
    [InlineData((int)FileAttributes.ReparsePoint)]
    public async Task RejectsLinks(int attributes) {
        Pack(("plugin.json", Package.ToJson()), ("clock.dll", "target"));
        using (var archive = ZipFile.Open(ZipPath, ZipArchiveMode.Update))
            archive.GetEntry("clock.dll")!.ExternalAttributes = attributes;
        await AssertInvalid();
    }

    [Fact]
    public async Task RejectsManifestChangesAfterConfirmation() {
        Pack(("plugin.json", Package.ToJson()), ("clock.dll", "new"));
        var confirmed = await _store.InspectAsync(ZipPath, default);
        Pack(("plugin.json", (Package with { Dependencies = ["extra"] }).ToJson()), ("clock.dll", "new"));
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.StageAsync(ZipPath, confirmed, _discovery, [], default));
        Assert.Empty(_store.ReadChanges());
        AssertActiveUnchanged();
    }

    [Fact]
    public async Task RejectsTruncatedArchive() {
        Pack(("plugin.json", Package.ToJson()), ("clock.dll", "new"));
        using (var output = File.OpenWrite(ZipPath))
            output.SetLength(output.Length - 20);
        await AssertInvalid();
    }

    [Theory]
    [InlineData(2U)]
    [InlineData(4U)]
    [InlineData(2147483649U)]
    public async Task RejectsPayloadLengthMismatchOrOversizeBeforePublishing(uint declared) {
        Pack(("plugin.json", Package.ToJson()), ("clock.dll", "new"));
        var bytes = File.ReadAllBytes(ZipPath);
        // Only change the last central directory entry's uncompressed size; the stored bytes remain readable.
        int header = bytes.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header + 24), declared);
        File.WriteAllBytes(ZipPath, bytes);
        if (declared > WallpaperPackage.MaxSingleFileBytes)
            await Assert.ThrowsAsync<InvalidDataException>(() => _store.InspectAsync(ZipPath, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Stage());
        Assert.Empty(_store.ReadChanges());
        AssertActiveUnchanged();
    }

    [Fact]
    public async Task CancellationDoesNotPublishOrModifyExistingPlugin() {
        Pack(("plugin.json", Package.ToJson()), ("clock.dll", "new"));
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.CopyPackageAsync(ZipPath, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.InspectAsync(ZipPath, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Stage(cancelled));
        Assert.Empty(_store.ReadChanges());
        AssertActiveUnchanged();
    }
}
