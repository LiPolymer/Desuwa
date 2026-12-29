using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Desuwa.Framework.Plugins;
using Desuwa.Services;

namespace Desuwa.Tests;

public sealed class PluginInstallStoreTests : IDisposable {
    readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desuwa-install-");
    static readonly JsonSerializerOptions JournalJson = new() { Converters = { new JsonStringEnumConverter() } };
    static readonly HashSet<string> BuiltIns = ["desuwa.core"];
    string Plugins => Path.Combine(_root.FullName, "plugins");
    string Active(string folder) => Path.Combine(Plugins, folder);
    string Transaction(PluginChange change) => Path.Combine(_root.FullName, "plugin-state", "changes", change.Key.ToString("N"));
    PluginDiscovery Discover(params string[] development) => PluginLoader.Discover(Plugins, development);
    public void Dispose() => _root.Delete(true);

    PluginInstallStore Recover() {
        var store = new PluginInstallStore(_root.FullName);
        store.RecoverInterrupted();
        return store;
    }

    PluginInstallStore Boot(bool safe = false, string? disabled = null, params string[] development) {
        var store = Recover();
        var ids = new HashSet<string>();
        if (disabled != null) ids.Add(disabled);
        store.BeginBoot(Discover(development), ids, safe, BuiltIns);
        return store;
    }

    static PluginManifest Manifest(string id = "sample.a", string version = "1.0.0", params string[] dependencies) => new() {
        Id = id, Name = id, Version = version, Dependencies = dependencies, EntryAssembly = "main.dll"
    };

    static void Put(string directory, PluginManifest manifest, string payload = "old") {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, PluginManifest.FileName), manifest.ToJson());
        File.WriteAllText(Path.Combine(directory, "main.dll"), payload);
    }

    static string Payload(string directory) => File.ReadAllText(Path.Combine(directory, "main.dll"));

    async Task<PluginChange> Stage(PluginInstallStore store, PluginManifest manifest, CancellationToken token = default) {
        var path = Path.Combine(_root.FullName, Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) {
            using (var writer = new StreamWriter(zip.CreateEntry(PluginManifest.FileName).Open())) writer.Write(manifest.ToJson());
            using (var writer = new StreamWriter(zip.CreateEntry("main.dll").Open())) writer.Write("new");
        }
        return await store.StageAsync(path, manifest, Discover(), BuiltIns, token);
    }

    PluginLoadResult Result(PluginChange change, PluginLoadStatus status = PluginLoadStatus.Loaded) =>
        new(change.Id, status, change.Next, status == PluginLoadStatus.Failed ? "registration failed" : null,
            PluginDirectory: Active(change.Folder));

    [Fact]
    public async Task UpdateReplacesWholeDiscoveredFolderAndKeepsBackupUntilBootCompletes() {
        var active = Active("renamed");
        Put(active, Manifest());
        File.WriteAllText(Path.Combine(active, "obsolete.txt"), "v1 only");
        var change = await Stage(Recover(), Manifest(version: "2.0.0"));
        Assert.Equal("renamed", change.Folder);
        Assert.Equal(PluginChangeKind.Update, change.Kind);
        Assert.Equal("1.0.0", PluginManifest.LoadFromDirectory(active).Version);
        Assert.Equal("old", Payload(active));
        Assert.False(Directory.Exists(Active(change.Id)));

        var trial = Boot();
        Assert.Equal(PluginChangePhase.Trial, Assert.Single(trial.ReadChanges()).Phase);
        Assert.Equal("2.0.0", PluginManifest.LoadFromDirectory(active).Version);
        Assert.False(File.Exists(Path.Combine(active, "obsolete.txt")));
        trial.RecordResults([Result(change)]);
        Assert.Equal("old", Payload(Path.Combine(Transaction(change), "old")));
        trial.CompleteBoot();
        Assert.False(Directory.Exists(Transaction(change)));
        var restarted = Recover();
        Assert.Empty(restarted.ReadChanges());
        Assert.Empty(restarted.LastResults);
        Assert.Equal("new", Payload(active));
    }

    [Fact]
    public async Task FailedUpdateAndSuccessfulInstallFinishIndependentlyAndRetryClearsFailure() {
        var active = Active("custom");
        Put(active, Manifest());
        var data = Directory.CreateDirectory(Path.Combine(_root.FullName, "plugin-data", "sample.a"));
        var prefs = Path.Combine(data.FullName, "prefs");
        File.WriteAllText(prefs, "mine");
        var store = Recover();
        var update = await Stage(store, Manifest(version: "2.0.0"));
        var install = await Stage(store, Manifest("sample.b"));
        var trial = Boot();
        trial.RecordResults([Result(install), Result(update, PluginLoadStatus.Failed)]);
        trial.CompleteBoot();
        Assert.Equal(PluginChangePhase.Rollback, Assert.Single(trial.ReadChanges()).Phase);
        Assert.Equal("new", Payload(active));
        var restarted = Recover();
        Assert.Equal("old", Payload(active));
        Assert.Equal("new", Payload(Active(install.Folder)));
        Assert.Equal("mine", File.ReadAllText(prefs));
        var failure = Assert.Single(restarted.LastResults).Value;
        Assert.Equal(update.Key, failure.Key);
        Assert.Equal("2.0.0", failure.Next?.Version);
        Assert.Contains("registration failed", failure.Error);

        var retry = await Stage(restarted, update.Next!);
        trial = Boot();
        trial.RecordResults([Result(retry)]);
        trial.CompleteBoot();
        Assert.Empty(Recover().LastResults);
        Assert.Equal("new", Payload(active));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstInstallRequiresSuccessAtItsOwnPath(bool otherPath) {
        var install = await Stage(Recover(), Manifest());
        var trial = Boot();
        var wrong = Result(install) with { PluginDirectory = Path.Combine(_root.FullName, "development") };
        trial.RecordResults(otherPath ? [wrong] : [Result(install, PluginLoadStatus.Failed)]);
        trial.CompleteBoot();
        Assert.Equal(PluginChangePhase.Rollback, Assert.Single(trial.ReadChanges()).Phase);
        var restarted = Recover();
        Assert.False(Directory.Exists(Active(install.Folder)));
        Assert.Empty(restarted.ReadChanges());
        Assert.Equal(install.Key, Assert.Single(restarted.LastResults).Value.Key);
    }

    [Fact]
    public async Task CancelledStagingAndWithdrawnChangesCannotAffectNextBoot() {
        Put(Active("a"), Manifest());
        var store = Recover();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Stage(store, Manifest(), new CancellationToken(true)));
        Assert.Empty(store.ReadChanges());
        var update = await Stage(store, Manifest());
        var install = await Stage(store, Manifest("sample.b"));
        store.Cancel(update.Key);
        store.Cancel(install.Key);
        var removal = store.StageRemoval(Assert.Single(Discover().Candidates));
        store.Cancel(removal.Key);
        Assert.Empty(Boot().ReadChanges());
        Assert.Equal("old", Payload(Active("a")));
        Assert.False(Directory.Exists(Active(install.Id)));
    }

    [Fact]
    public void RemovalTargetsOneDuplicateEvenWhenDisabledButWaitsInSafeMode() {
        Put(Active("one"), Manifest());
        Put(Active("two"), Manifest());
        var chosen = Discover().Candidates.Single(c => c.Directory == Active("two"));
        var removal = Recover().StageRemoval(chosen);
        Assert.Equal(removal.Key, Assert.Single(Boot(safe: true).ReadChanges()).Key);
        Assert.True(Directory.Exists(chosen.Directory));
        Assert.Empty(Boot(disabled: chosen.Manifest.Id).ReadChanges());
        Assert.False(Directory.Exists(chosen.Directory));
        Assert.Equal("old", Payload(Active("one")));
        Assert.Empty(Recover().LastResults);
    }

    [Fact]
    public void OnlyManagedEmptyLegacyMarkersAreImportedAndCancellationSticks() {
        var valid = Active("valid");
        var dev = Active("development");
        var unknown = Directory.CreateDirectory(Active("unknown")).FullName;
        var nonempty = Active("nonempty");
        Put(valid, Manifest());
        Put(dev, Manifest("sample.dev"));
        Put(nonempty, Manifest("sample.nonempty"));
        static string Marker(string path) => Path.Combine(path, ".uninstall");
        foreach (var path in new[] { valid, dev, unknown }) File.WriteAllText(Marker(path), "");
        File.WriteAllText(Marker(nonempty), "not a marker");
        var store = Boot(true, null, dev);
        var change = Assert.Single(store.ReadChanges());
        Assert.Equal(PluginChangeKind.Remove, change.Kind);
        Assert.Equal("valid", change.Folder);
        Assert.False(File.Exists(Marker(valid)));
        File.WriteAllText(Marker(valid), ""); // crash between publishing the change and deleting the marker
        store = Boot(true, null, dev);
        Assert.Equal(change.Key, Assert.Single(store.ReadChanges()).Key);
        store.Cancel(change.Key);
        Assert.Empty(Boot(false, null, dev).ReadChanges());
        Assert.Equal("old", Payload(valid));
        foreach (var path in new[] { dev, unknown, nonempty }) Assert.True(File.Exists(Marker(path)));
    }

    [Fact]
    public async Task DisabledAndShadowedUpdatesStayPendingUntilUnblocked() {
        Put(Active("original"), Manifest());
        var change = await Stage(Recover(), Manifest(version: "2.0.0"));
        var dev = Path.Combine(_root.FullName, "dev");
        Put(dev, Manifest(), "dev");
        foreach (var disabled in new[] { true, false }) {
            var store = disabled ? Boot(disabled: change.Id) : Boot(false, null, dev);
            var pending = Assert.Single(store.ReadChanges());
            Assert.Equal(PluginChangePhase.Pending, pending.Phase);
            Assert.False(string.IsNullOrWhiteSpace(pending.Error));
            Assert.Equal("old", Payload(Active(change.Folder)));
            Assert.Equal("dev", Payload(dev));
        }
        Assert.Equal(PluginChangePhase.Trial, Assert.Single(Boot().ReadChanges()).Phase);
        Assert.Equal("new", Payload(Active(change.Folder)));
    }

    [Fact]
    public async Task DependenciesCanArriveLaterAndSwitchTogetherInReverseAlphabeticalOrder() {
        var dependent = await Stage(Recover(), Manifest("a.child", "1.0.0", "z.parent", "desuwa.core"));
        var blocked = Boot();
        var pending = Assert.Single(blocked.ReadChanges());
        Assert.Equal(PluginChangePhase.Pending, pending.Phase);
        Assert.False(string.IsNullOrWhiteSpace(pending.Error));
        Assert.False(Directory.Exists(Active(dependent.Id)));
        var parent = await Stage(blocked, Manifest("z.parent"));
        var trial = Boot();
        Assert.Equal("new", Payload(Active(parent.Id)));
        Assert.Equal("new", Payload(Active(dependent.Id)));
        trial.RecordResults([Result(parent), Result(dependent)]);
        trial.CompleteBoot();
        var restarted = Recover();
        Assert.Empty(restarted.ReadChanges());
        Assert.Empty(restarted.LastResults);
    }

    void Journal(PluginChange change) {
        var dir = Directory.CreateDirectory(Transaction(change));
        File.WriteAllText(Path.Combine(dir.FullName, "change.json"), JsonSerializer.Serialize(change, JournalJson));
    }

    // Both payloads deliberately have identical manifests: only the move boundaries distinguish a reinstall.
    [Theory]
    [InlineData("Switching", "active", "new")]
    [InlineData("Switching", "old", "new")]
    [InlineData("Switching", "old", "active")]
    [InlineData("Trial", "old", "active")]
    [InlineData("Rollback", "old", "active")]
    [InlineData("Rollback", "old", "rejected")]
    [InlineData("Rollback", "active", "rejected")]
    [InlineData("Switching", null, "new")]
    [InlineData("Switching", null, "active")]
    [InlineData("Rollback", null, "rejected")]
    [InlineData("Switching", "active", null)]
    [InlineData("Switching", "old", null)]
    [InlineData("Rollback", "active", null)]
    public void ReplayInterruptedMovesTwiceRestoresExactlyTheOriginal(string phase, string? previous, string? next) {
        var manifest = Manifest();
        var kind = previous == null ? PluginChangeKind.Install : next == null ? PluginChangeKind.Remove : PluginChangeKind.Update;
        var change = new PluginChange(Guid.NewGuid(), manifest.Id, manifest.Id, kind, Enum.Parse<PluginChangePhase>(phase),
            previous == null ? null : manifest, next == null ? null : manifest, null);
        Journal(change);
        var active = Active(change.Folder);
        Directory.CreateDirectory(Plugins);
        string Location(string name) => name == "active" ? active : Path.Combine(Transaction(change), name);
        if (previous != null) Put(Location(previous), manifest);
        if (next != null) Put(Location(next), manifest, "new");
        for (int i = 0; i < 2; i++) {
            var store = Recover();
            Assert.Empty(store.ReadChanges());
            Assert.Empty(store.BlockedDirectories);
            Assert.False(Directory.Exists(Transaction(change)));
            Assert.Equal(change.Key, Assert.Single(store.LastResults).Value.Key);
            if (previous == null) Assert.False(Directory.Exists(active));
            else Assert.Equal("old", Payload(active));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommittedCleanupNeverRollsBackEvenWithPartiallyDeletedBackup(bool partial) {
        var manifest = Manifest();
        var change = new PluginChange(Guid.NewGuid(), manifest.Id, "renamed", PluginChangeKind.Update,
            PluginChangePhase.Committed, manifest, manifest, null);
        Journal(change);
        Put(Active(change.Folder), manifest, "new");
        var old = Path.Combine(Transaction(change), "old");
        Put(old, manifest);
        if (partial) File.Delete(Path.Combine(old, PluginManifest.FileName));
        for (int i = 0; i < 2; i++) {
            Assert.Empty(Recover().LastResults);
            Assert.Equal("new", Payload(Active(change.Folder)));
            Assert.False(Directory.Exists(Transaction(change)));
        }
    }

    [Fact]
    public async Task CorruptJournalForcesReadOnlyAndPreservesEvidence() {
        var change = await Stage(Recover(), Manifest());
        var journal = Path.Combine(Transaction(change), "change.json");
        File.WriteAllText(journal, "{");
        var store = Recover();
        Assert.True(store.ReadOnly);
        Assert.NotEmpty(store.Notices);
        Assert.Equal("{", File.ReadAllText(journal));
        Assert.Equal("new", Payload(Path.Combine(Transaction(change), "new")));
        Assert.False(Directory.Exists(Active(change.Folder)));
    }

    [Fact]
    public async Task ForeignReplacementDuringTrialIsNeitherOverwrittenNorLoaded() {
        var active = Active("custom");
        Put(active, Manifest());
        var change = await Stage(Recover(), Manifest(version: "2.0.0"));
        Boot();
        Put(active, Manifest("foreign"), "foreign");
        for (int i = 0; i < 2; i++) {
            var store = Recover();
            Assert.Contains(active, store.BlockedDirectories);
            Assert.Equal("foreign", Payload(active));
            Assert.Equal("old", Payload(Path.Combine(Transaction(change), "old")));
            Assert.True(File.Exists(Path.Combine(Transaction(change), "change.json")));
        }
    }

    [Fact]
    public async Task LockedManifestDuringRollbackKeepsBothCopiesUntilRetry() {
        if (!OperatingSystem.IsWindows()) return;
        var active = Active("custom");
        Put(active, Manifest());
        var change = await Stage(Recover(), Manifest(version: "2.0.0"));
        Boot();
        using (File.Open(Path.Combine(active, PluginManifest.FileName), FileMode.Open, FileAccess.Read, FileShare.None)) {
            var blocked = Recover();
            Assert.Contains(active, blocked.BlockedDirectories);
            Assert.Equal("new", Payload(active));
            Assert.Equal("old", Payload(Path.Combine(Transaction(change), "old")));
        }
        Assert.Empty(Recover().BlockedDirectories);
        Assert.Equal("old", Payload(active));
    }
}
