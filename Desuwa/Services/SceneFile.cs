using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed class SceneFile(string path, SceneSerializer serializer) {
    readonly string _path = Path.GetFullPath(path);
    string BackupPath => _path + ".bak";
    byte[]? _originalHash;
    bool _corrupt;

    internal string? Notice { get; private set; }
    internal bool IsReadOnly { get; private set; }

    internal SceneDocument? Load(out byte[]? snapshot) {
        snapshot = null;
        Notice = null;
        IsReadOnly = false;
        _originalHash = null;
        _corrupt = false;
        try {
            if (ReadIfPresent(_path) is { } original) {
                _originalHash = SHA256.HashData(original);
                snapshot = original;
                return serializer.Deserialize(original);
            }
        } catch (UnsupportedSceneVersionException e) {
            return Unsupported(_path, e);
        } catch (JsonException) {
            snapshot = null;
            _corrupt = true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Without a fingerprint we can't safely replace even a broken file.
            IsReadOnly = true;
        }

        try {
            if (ReadIfPresent(BackupPath) is { } backup) {
                snapshot = backup;
                var document = serializer.Deserialize(backup);
                Notice = IsReadOnly
                    ? $"已载入备份，但无法读取原文件，当前为只读。请检查文件权限后重启：{_path}"
                    : _corrupt
                        ? $"场景文件损坏，已从备份恢复。保存时会保留损坏的原文件：{_path}"
                        : $"场景文件缺失，已从备份恢复：{BackupPath}";
                return document;
            }
            if (!_corrupt && !IsReadOnly) return null;
        } catch (UnsupportedSceneVersionException e) {
            return Unsupported(BackupPath, e);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
            snapshot = null;
            // Neither copy can be loaded. Leave both untouched.
        }

        IsReadOnly = true;
        Notice = $"无法载入场景或备份，当前为只读。请检查或恢复以下文件后重启：{_path}（备份：{BackupPath}）";
        return null;
    }

    SceneDocument? Unsupported(string file, UnsupportedSceneVersionException error) {
        IsReadOnly = true;
        Notice = error.Version < SceneSerializer.CurrentVersion
            ? $"不支持旧版场景（v{error.Version}），原文件已保留：{file}"
            : $"场景版本过高，当前为只读。请更新 Desuwa 后再打开：{file}";
        return error.Preview;
    }

    static byte[]? ReadIfPresent(string file) {
        try {
            return File.ReadAllBytes(file);
        } catch (FileNotFoundException) {
            return null;
        } catch (DirectoryNotFoundException) {
            return null;
        }
    }

    internal void SaveDocument(SceneDocument document) => Save(serializer.Serialize(document));

    internal void Save(byte[] snapshot) {
        if (IsReadOnly) throw new IOException(Notice);
        var hash = SHA256.HashData(snapshot);
        if (!_corrupt && hash.AsSpan().SequenceEqual(_originalHash)) {
            VerifyOriginal();
            return;
        }

        serializer.Deserialize(snapshot);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try {
            using (output) {
                output.Write(snapshot);
                output.Flush(flushToDisk: true);
                output.Position = 0;
                if (!SHA256.HashData(output).AsSpan().SequenceEqual(hash))
                    throw new IOException($"场景文件写入校验失败：{temp}");
            }

            // Serialize the check and replace across instances, not just within this process.
            using var guard = File.OpenHandle(_path + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, FileOptions.DeleteOnClose);
            if (_originalHash is null) {
                File.Move(temp, _path);
            } else {
                VerifyOriginal();
                var backup = _corrupt ? $"{_path}.corrupt-{Guid.NewGuid():N}" : BackupPath;
                File.Replace(temp, _path, backup);
            }
            _originalHash = hash;
            _corrupt = false;
        } finally {
            File.Delete(temp);
        }
    }

    void VerifyOriginal() {
        using var original = File.OpenRead(_path);
        if (!SHA256.HashData(original).AsSpan().SequenceEqual(_originalHash))
            throw new IOException($"场景文件已被其他程序修改。为避免覆盖，请重启后再编辑：{_path}");
    }
}
