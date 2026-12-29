using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal enum PluginChangeKind { Install, Update, Remove }
internal enum PluginChangePhase { Pending, Switching, Trial, Rollback, Committed }
internal sealed record PluginChange(Guid Key, string Id, string Folder, PluginChangeKind Kind, PluginChangePhase Phase,
    PluginManifest? Previous, PluginManifest? Next, string? Error);

internal sealed partial class PluginInstallStore(string baseDirectory) {
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    readonly List<string> _notices = [];
    readonly HashSet<string> _blocked = new(Names);
    readonly Dictionary<string, PluginChange> _last = new(Names);
    internal string State { get; } = Path.GetFullPath(Path.Combine(baseDirectory, "plugin-state"));
    internal string Plugins { get; } = Path.GetFullPath(Path.Combine(baseDirectory, "plugins"));
    internal IReadOnlyDictionary<string, PluginChange> LastResults => _last;
    internal IReadOnlyList<string> Notices => _notices;
    internal IReadOnlySet<string> BlockedDirectories => _blocked;
    internal bool ReadOnly { get; private set; }
    string Changes => Path.Combine(State, "changes");
    string LastFile => Path.Combine(State, "last-result.json");
    string Transaction(Guid key) => Path.Combine(Changes, key.ToString("N"));
    string Active(PluginChange op) => Path.Combine(Plugins, op.Folder);

    internal void DisableWrites(string reason) {
        ReadOnly = true;
        _notices.Add(reason);
    }

    internal static bool StorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or ArgumentException or InvalidDataException or NotSupportedException;

    internal static void WriteJson<T>(string path, T data) {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                JsonSerializer.Serialize(output, data, Json);
                output.Flush(true);
            }
            File.Move(temp, path, true);
        } finally {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static void CheckPath(string path) {
        try {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"不能操作链接：{path}");
        } catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { }
    }

    void EnsureWritable() {
        if (ReadOnly) throw new IOException("插件目录只读。");
        CheckPath(State);
        CheckPath(Plugins);
        CheckPath(Changes);
    }

    static bool IsDeviceName(string name) {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "AUX" or "NUL" or "PRN" or "CLOCK$" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³';
    }

    static void Validate(PluginChange op) {
        var name = op.Folder;
        if (op.Key == Guid.Empty || op.Next is { Dependencies: null } || op.Previous is { Dependencies: null } ||
            string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' ') || IsDeviceName(name) ||
            (op.Kind != PluginChangeKind.Install) != (op.Previous != null) ||
            (op.Kind != PluginChangeKind.Remove) != (op.Next != null) ||
            op.Previous != null && op.Previous.Id != op.Id || op.Next != null && op.Next.Id != op.Id ||
            op.Kind == PluginChangeKind.Install && name != op.Id)
            throw new InvalidDataException("无效的插件变更记录。");
        op.Previous?.Validate();
        op.Next?.Validate();
    }

    internal IReadOnlyList<PluginChange> ReadChanges() {
        var result = new List<PluginChange>();
        var targets = new HashSet<string>(Names);
        string current = Changes;
        try {
            CheckPath(State);
            CheckPath(Changes);
            if (!Directory.Exists(Changes)) return result;
            foreach (var dir in Directory.EnumerateDirectories(Changes)) {
                current = dir;
                CheckPath(dir);
                var path = Path.Combine(dir, "change.json");
                CheckPath(path);
                if (!File.Exists(path)) {
                    if (Directory.Exists(Path.Combine(dir, "old")) || Directory.Exists(Path.Combine(dir, "rejected")))
                        throw new InvalidDataException("恢复目录缺少变更记录。");
                    continue; // Staging did not reach publication.
                }
                var op = JsonSerializer.Deserialize<PluginChange>(File.ReadAllBytes(path), Json)
                    ?? throw new InvalidDataException("空变更记录。");
                Validate(op);
                if (!Names.Equals(Transaction(op.Key), dir) || !targets.Add(op.Folder))
                    throw new InvalidDataException("变更目录与记录不一致或重复。");
                result.Add(op);
            }
        } catch (Exception ex) when (StorageError(ex)) {
            DisableWrites($"无法安全读取变更记录 {current}：{ex.Message}");
        }
        return result;
    }

    PluginChange Save(PluginChange change) {
        EnsureWritable();
        Validate(change);
        var dir = Transaction(change.Key);
        CheckPath(dir);
        Directory.CreateDirectory(dir);
        WriteJson(Path.Combine(dir, "change.json"), change);
        return change;
    }

    void RequireAvailable(string folder) {
        if (ReadChanges().Any(c => Names.Equals(c.Folder, folder)))
            throw new InvalidDataException("已有待处理变更，请先撤销。");
        EnsureWritable();
    }

    static void RequireManifest(string path, PluginManifest expected) {
        CheckPath(path);
        CheckPath(Path.Combine(path, PluginManifest.FileName));
        if (PluginManifest.LoadFromDirectory(path).ToJson() != expected.ToJson())
            throw new InvalidDataException($"插件目录已变更：{path}");
    }

    internal PluginChange PlanInstall(PluginManifest confirmed, PluginDiscovery discovery, IReadOnlyCollection<string> builtIns) {
        confirmed.Validate();
        var id = confirmed.Id;
        if (builtIns.Contains(id, Names)) throw new InvalidDataException("不能覆盖内置插件。");
        if (!PluginApiVersion.IsCompatible(confirmed.ParsedMinApiVersion, out var reason)) throw new InvalidDataException(reason);
        var matches = discovery.Candidates.Where(c => c.Origin == PluginOrigin.Installed && Names.Equals(c.Manifest.Id, id)).ToArray();
        if (matches.Length > 1 || matches.Length == 1 && matches[0].Manifest.Id != id)
            throw new InvalidDataException("已有同名插件，请先解决 ID 冲突。");
        var previous = matches.FirstOrDefault();
        var folder = previous == null ? id : Path.GetFileName(previous.Directory);
        var op = new PluginChange(Guid.NewGuid(), id, folder, previous == null ? PluginChangeKind.Install : PluginChangeKind.Update,
            PluginChangePhase.Pending, previous?.Manifest, confirmed, null);
        Validate(op);
        RequireAvailable(folder);
        if (previous != null && !Names.Equals(previous.Directory, Active(op))) throw new InvalidDataException("不是受管安装目录。");
        CheckOriginal(op);
        return op;
    }

    internal async Task<PluginChange> StageAsync(string zipPath, PluginManifest confirmed, PluginDiscovery discovery,
        IReadOnlyCollection<string> builtIns, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var op = PlanInstall(confirmed, discovery, builtIns);
        var dir = Transaction(op.Key);
        try {
            var payload = Directory.CreateDirectory(Path.Combine(dir, "new")).FullName;
            await ExtractAsync(zipPath, payload, confirmed, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            RequireAvailable(op.Folder);
            CheckOriginal(op);
            return Save(op);
        } catch {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            throw;
        }
    }

    void CheckOriginal(PluginChange op) {
        var target = Active(op);
        CheckPath(target);
        if (op.Previous != null) RequireManifest(target, op.Previous);
        else if (Path.Exists(target)) throw new InvalidDataException($"安装位置已占用：{target}");
    }

    internal PluginChange StageRemoval(PluginCandidate installed) {
        var folder = Path.GetFileName(installed.Directory);
        var op = new PluginChange(Guid.NewGuid(), installed.Manifest.Id, folder, PluginChangeKind.Remove,
            PluginChangePhase.Pending, installed.Manifest, null, null);
        Validate(op);
        if (installed.Origin != PluginOrigin.Installed || !Names.Equals(Active(op), installed.Directory))
            throw new InvalidDataException("不能移除此目录。");
        RequireAvailable(folder);
        CheckOriginal(op);
        return Save(op);
    }

    internal void Cancel(Guid key) {
        var change = ReadChanges().SingleOrDefault(c => c.Key == key);
        if (change?.Phase != PluginChangePhase.Pending) throw new InvalidDataException("该操作已执行，不能撤销。");
        Retire(change);
    }

    void Retire(PluginChange op) {
        EnsureWritable();
        var root = Path.Combine(State, "cancelled");
        CheckPath(root);
        Directory.CreateDirectory(root);
        var trash = Path.Combine(root, op.Key.ToString("N"));
        Directory.Move(Transaction(op.Key), trash);
        try { Directory.Delete(trash, true); }
        catch (Exception ex) when (StorageError(ex)) { _notices.Add($"无法清理暂存目录 {trash}：{ex.Message}"); }
    }
}
