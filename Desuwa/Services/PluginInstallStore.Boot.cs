using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal sealed partial class PluginInstallStore {
    readonly HashSet<Guid> _accepted = [];

    internal void RecoverInterrupted() {
        if (ReadOnly) return;
        var ops = ReadChanges();
        if (ReadOnly) return;
        try {
            EnsureWritable();
            CheckPath(LastFile);
            if (File.Exists(LastFile)) {
                var history = JsonSerializer.Deserialize<Dictionary<string, PluginChange>>(File.ReadAllBytes(LastFile), Json);
                foreach (var (folder, change) in history ?? []) {
                    if (change == null || change.Folder != folder) throw new InvalidDataException("无效的插件恢复记录。");
                    Validate(change);
                    _last[folder] = change;
                }
            }
        } catch (Exception ex) when (StorageError(ex)) {
            DisableWrites($"无法读取插件状态：{ex.Message}");
            return;
        }
        foreach (var op in ops) {
            if (op.Phase == PluginChangePhase.Pending) continue;
            if (op.Phase == PluginChangePhase.Committed) Finish(op);
            else Recover(op);
        }
    }

    void Recover(PluginChange op) {
        try {
            var failed = Save(op with { Phase = PluginChangePhase.Rollback, Error = op.Error ?? "上次启动未完成。" });
            Restore(failed);
            _last[op.Folder] = failed;
            WriteJson(LastFile, _last);
            Retire(failed);
        } catch (Exception ex) when (StorageError(ex)) {
            _blocked.Add(Active(op));
            _notices.Add($"无法恢复 {Active(op)}，已停止加载，请检查 {Transaction(op.Key)}：{ex.Message}");
        }
    }

    // Directory moves are the durable evidence of progress, including same-version reinstalls.
    void Restore(PluginChange op) {
        var target = Active(op);
        var root = Transaction(op.Key);
        var old = Path.Combine(root, "old");
        var staged = Path.Combine(root, "new");
        var rejected = Path.Combine(root, "rejected");
        CheckPath(target);
        CheckPath(old);
        CheckPath(staged);
        CheckPath(rejected);
        bool backup = Directory.Exists(old), fresh = Directory.Exists(staged), removed = Directory.Exists(rejected);
        if (fresh && removed || backup && op.Previous == null || (fresh || removed) && op.Next == null)
            throw new InvalidDataException("备份与变更记录不符。");
        if (backup) RequireManifest(old, op.Previous!);
        if (fresh) RequireManifest(staged, op.Next!);
        if (removed) RequireManifest(rejected, op.Next!);
        if (op.Next != null && !fresh && !removed) {
            if (op.Previous != null && !backup) throw new InvalidDataException("无法确认旧版位置。");
            RequireManifest(target, op.Next);
            Directory.Move(target, rejected);
        }
        if (backup) {
            if (Path.Exists(target)) throw new InvalidDataException("旧版目录已被占用。");
            Directory.Move(old, target);
        }
        CheckOriginal(op);
    }

    void Finish(PluginChange op) {
        try {
            if (_last.Remove(op.Folder)) WriteJson(LastFile, _last);
            var root = Transaction(op.Key);
            foreach (var name in new[] { "old", "new", "rejected" }) {
                var path = Path.Combine(root, name);
                CheckPath(path);
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            File.Delete(Path.Combine(root, "change.json"));
            Directory.Delete(root);
        } catch (Exception ex) when (StorageError(ex)) {
            _notices.Add($"下次启动将重试清理 {Transaction(op.Key)}：{ex.Message}");
        }
    }

    void ImportMarkers(PluginDiscovery discovery) {
        foreach (var item in discovery.Candidates) {
            if (item.Origin != PluginOrigin.Installed || _blocked.Contains(item.Directory)) continue;
            var marker = Path.Combine(item.Directory, ".uninstall");
            try {
                if (!File.Exists(marker)) continue;
                CheckPath(marker);
                if (new FileInfo(marker).Length != 0) continue;
                var prior = ReadChanges().SingleOrDefault(op => Names.Equals(Active(op), item.Directory));
                if (prior == null) StageRemoval(item);
                else if (prior.Kind != PluginChangeKind.Remove) throw new InvalidDataException("已有其他待执行变更。");
                File.Delete(marker);
            } catch (Exception ex) when (StorageError(ex)) {
                _notices.Add($"无法导入移除标记 {marker}：{ex.Message}");
            }
        }
    }

    internal void BeginBoot(PluginDiscovery discovery, IReadOnlySet<string> disabled, bool safeMode, IReadOnlySet<string> builtIns) {
        if (ReadOnly) return;
        ImportMarkers(discovery);
        if (safeMode || ReadOnly) return;
        var pending = ReadChanges().Where(op => op.Phase == PluginChangePhase.Pending && !_blocked.Contains(Active(op)))
            .OrderBy(op => op.Folder, Names).ToArray();
        if (ReadOnly || pending.Length == 0) return;
        var installed = discovery.Candidates.Where(c => !_blocked.Contains(c.Directory)).ToList();
        foreach (var op in pending.Where(c => c.Kind == PluginChangeKind.Remove)) {
            if (!installed.Any(c => c.Origin == PluginOrigin.Installed && Names.Equals(c.Directory, Active(op)))) {
                Defer(op, "安装目录不可用或由开发目录占用。");
                continue;
            }
            if (Switch(op)) installed.RemoveAll(c => Names.Equals(c.Directory, Active(op)));
        }

        var expected = new Dictionary<string, PluginManifest>(Names);
        var overrides = new HashSet<string>(Names);
        var conflicts = new HashSet<string>(Names);
        foreach (var group in installed.GroupBy(c => c.Manifest.Id, Names)) {
            bool dev = group.Any(c => c.Origin == PluginOrigin.Development);
            if (dev) overrides.Add(group.Key);
            var choices = group.Where(c => !dev || c.Origin == PluginOrigin.Development).ToArray();
            if (choices.Length != 1) { conflicts.Add(group.Key); continue; }
            var m = choices[0].Manifest;
            if ((dev || !disabled.Contains(m.Id)) && PluginApiVersion.IsCompatible(m.ParsedMinApiVersion, out _)) expected.Add(m.Id, m);
        }
        var changes = new List<PluginChange>();
        foreach (var op in pending.Where(c => c.Next != null)) {
            if (builtIns.Contains(op.Id, Names) || conflicts.Contains(op.Id)) Defer(op, "插件 ID 冲突。");
            else if (overrides.Contains(op.Id)) Defer(op, "开发版覆盖中。");
            else if (disabled.Contains(op.Id)) Defer(op, "请先启用此插件。");
            else if (!PluginApiVersion.IsCompatible(op.Next!.ParsedMinApiVersion, out var reason)) Defer(op, reason!);
            else if (installed.Any(c => Names.Equals(c.Manifest.Id, op.Id) && !Names.Equals(c.Directory, Active(op)))) Defer(op, "安装位置已改变。");
            else {
                expected[op.Id] = op.Next;
                changes.Add(op);
            }
        }
        PluginLoader.OrderByDependencies(expected.Values.ToArray(), builtIns, out var unresolved);
        foreach (var op in changes) {
            var issue = unresolved.FirstOrDefault(x => x.Manifest.Id == op.Id).Reason;
            if (issue != null) Defer(op, issue);
            else Switch(op);
        }
    }

    void Defer(PluginChange op, string reason) {
        if (op.Error == reason) return;
        try { Save(op with { Error = reason }); }
        catch (Exception ex) when (StorageError(ex)) { _notices.Add($"无法记录 {op.Id} 的待办：{ex.Message}"); }
    }

    bool Switch(PluginChange op) {
        var root = Transaction(op.Key);
        var staged = Path.Combine(root, "new");
        try {
            EnsureWritable();
            CheckOriginal(op);
            if (op.Next != null) {
                RequireManifest(staged, op.Next);
                PluginLoader.ResolveEntryAssemblyPath(staged, op.Next);
            }
            Directory.CreateDirectory(Plugins);
            op = Save(op with { Phase = PluginChangePhase.Switching, Error = null });
            if (op.Previous != null) Directory.Move(Active(op), Path.Combine(root, "old"));
            if (op.Next == null) Finish(Save(op with { Phase = PluginChangePhase.Committed }));
            else {
                Directory.Move(staged, Active(op));
                Save(op with { Phase = PluginChangePhase.Trial });
            }
            return true;
        } catch (Exception ex) when (StorageError(ex)) {
            if (op.Phase == PluginChangePhase.Switching) Recover(op with { Error = ex.Message });
            else {
                Defer(op, ex.Message);
                _blocked.Add(Active(op));
                _notices.Add($"无法切换 {Active(op)}：{ex.Message}");
            }
            return false;
        }
    }

    internal void RecordResults(IReadOnlyList<PluginLoadResult> results) {
        foreach (var op in ReadChanges()) {
            if (op.Phase != PluginChangePhase.Trial || _blocked.Contains(Active(op))) continue;
            var result = results.FirstOrDefault(r => !r.IsDevOverride && r.PluginId == op.Id && Names.Equals(r.PluginDirectory, Active(op)));
            if (result?.Status == PluginLoadStatus.Loaded) _accepted.Add(op.Key);
            else Save(op with { Phase = PluginChangePhase.Rollback, Error = result?.Error ?? "新版未能加载。" });
        }
    }

    internal void CompleteBoot() {
        foreach (var op in ReadChanges())
            if (op.Phase == PluginChangePhase.Trial && _accepted.Remove(op.Key))
                Finish(Save(op with { Phase = PluginChangePhase.Committed }));
    }
}
