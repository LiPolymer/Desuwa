using System.IO.Compression;
using Desuwa.Framework.Plugins;
using Desuwa.Services;
using Desuwa.ViewModels;

namespace Desuwa.Tests;

public sealed class PluginsViewModelTests : IDisposable {
    readonly string _root = Directory.CreateTempSubdirectory("desuwa-managed-").FullName;
    readonly AppSettings _settings = new();
    PluginStartup? _startup;
    public void Dispose() { _startup?.Dispose(); Directory.Delete(_root, true); }
    static PluginManifest Manifest(string id) => new() { Id = id, Name = id, Version = "1.0.0", EntryAssembly = "main.dll" };
    string Put(string folder, string id) {
        var path = Directory.CreateDirectory(Path.Combine(_root, "plugins", folder)).FullName;
        File.WriteAllText(Path.Combine(path, PluginManifest.FileName), Manifest(id).ToJson());
        return path;
    }
    async Task<PluginsViewModel> Start(params string[] args) {
        _startup?.Dispose();
        var loader = new PluginLoader(_root);
        _startup = new(_root, loader, _settings, args);
        _startup.Start(await _startup.DecideAsync());
        _startup.CompleteBoot();
        return new(loader, _settings, () => throw new InvalidOperationException(), _startup);
    }
    async Task Stage(PluginsViewModel vm, PluginManifest manifest) {
        string file = Path.Combine(_root, Guid.NewGuid() + ".zip");
        using (var archive = ZipFile.Open(file, ZipArchiveMode.Create)) {
            using (var writer = new StreamWriter(archive.CreateEntry(PluginManifest.FileName).Open())) writer.Write(manifest.ToJson());
            using (var writer = new StreamWriter(archive.CreateEntry("main.dll").Open())) writer.Write("not an assembly");
        }
        await vm.StageAsync(file, manifest, default);
    }

    [Fact]
    public async Task SafeModeInspectionUsesManifestWithoutAnEntryAssembly() {
        Put("custom", "a");
        _settings.DevMode = true;
        var vm = await Start("--safe-mode");
        Assert.Null(vm.Inspection);
        vm.DetailTabIndex = 4;
        Assert.Contains("main.dll", vm.Inspection);
        Assert.DoesNotContain("入口类型", vm.Inspection);
        Assert.Null(vm.SelectedPlugin!.Runtime?.EntryType);
    }

    [Fact]
    public async Task RestartTracksAllPendingItemsAndDisabledSettings() {
        Put("other", "b");
        var vm = await Start("--safe-mode");
        vm.SearchText = "absent";
        vm.FilterMode = 2;
        await Stage(vm, Manifest("a"));
        Assert.Equal("a", vm.SelectedPlugin!.Id);
        Assert.Null(vm.SelectedPlugin.Status);
        Assert.False(vm.SelectedPlugin.HasPluginDirectory);
        Assert.Equal(2, vm.FilteredPlugins.Count);
        vm.FilteredPlugins.Single(x => x.Id == "b").ToggleUninstallCommand.Execute(null);
        Assert.Equal(PluginChangeKind.Remove, vm.SelectedPlugin!.Pending!.Kind);
        vm.SelectedPlugin.ToggleUninstallCommand.Execute(null);
        Assert.True(vm.RestartRequired);
        vm.FilteredPlugins.Single(x => x.Id == "a").ToggleUninstallCommand.Execute(null);
        Assert.False(vm.RestartRequired);
        var row = Assert.Single(vm.FilteredPlugins);
        row.IsEnabled = false;
        Assert.True(vm.RestartRequired);
        Assert.Contains("b", _settings.DisabledPlugins);
        row.IsEnabled = true;
        Assert.False(vm.RestartRequired);
        Directory.CreateDirectory(Path.Combine(_root, "occupied"));
        File.Delete(_startup!.SettingsPath);
        Directory.Move(Path.Combine(_root, "occupied"), _startup.SettingsPath);
        row.IsEnabled = false;
        Assert.True(row.IsEnabled);
        Assert.Empty(_settings.DisabledPlugins);
        Assert.False(vm.RestartRequired);
        Assert.Contains("无法保存", vm.StatusMessage);
    }

    [Fact]
    public async Task OnlySelectedConflictIsRemovedAndInvalidManifestHasNoActions() {
        var a = Put("first", "duplicate");
        var b = Put("second", "duplicate");
        File.WriteAllText(Path.Combine(Put("bad", "other"), "plugin.json"), "{");
        var vm = await Start();
        var error = vm.FilteredPlugins.Single(r => r.IsFailed && r.Status != PluginLoadStatus.Conflict);
        Assert.False(error.CanToggle || error.CanUninstall || error.HasSettings || error.HasDataDirectory);
        vm.FilteredPlugins.Single(r => r.Location == b).ToggleUninstallCommand.Execute(null);
        Assert.Equal(b, vm.SelectedPlugin!.Location);
        Assert.Null(vm.FilteredPlugins.Single(r => r.Location == a).Pending);
        await Start();
        Assert.True(Directory.Exists(a));
        Assert.False(Directory.Exists(b));
    }

    [Fact]
    public async Task RejectedUpgradePreservesVersionAndReasonAfterRestart() {
        Put("custom", "a");
        var vm = await Start("--safe-mode");
        string preview = vm.DescribeInstall(Manifest("a") with { Version = "2.0.0", Dependencies = ["missing"] });
        Assert.Contains("v1.0.0 → v2.0.0", preview);
        Assert.Contains("missing：缺失", preview);
        await Stage(vm, Manifest("a") with { Version = "2.0.0" });
        Assert.Equal("1.0.0", vm.SelectedPlugin!.Version);
        Assert.Contains("2.0.0", vm.SelectedPlugin.ChangeLabel);
        vm = await Start();
        Assert.Equal("重启后回滚", vm.SelectedPlugin!.ChangeLabel);
        Assert.False(vm.SelectedPlugin.CanUninstall);
        Assert.True(vm.RestartRequired);
        vm = await Start("--safe-mode");
        Assert.Equal("1.0.0", vm.SelectedPlugin!.Version);
        Assert.Equal("已回滚", vm.SelectedPlugin.ChangeLabel);
        Assert.Contains("2.0.0", vm.SelectedPlugin.ErrorDetails);
        Assert.False(vm.RestartRequired);
    }
}
