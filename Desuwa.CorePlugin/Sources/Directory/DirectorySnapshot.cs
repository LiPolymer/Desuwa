using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Desuwa.CorePlugin.Sources.Directory;

internal readonly record struct DirectoryEntry(string Name, string Path, bool IsDirectory, long Length,
    DateTime Modified, string TypeName);

internal sealed record DirectorySnapshot(IReadOnlyDictionary<string, DirectoryEntry> Entries, string? Error = null) {
    internal static DirectorySnapshot Read(string path, CancellationToken token) {
        var entries = new Dictionary<string, DirectoryEntry>(StringComparer.Ordinal);
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // A binding can change folders, including to a different link to the same file.
        var scope = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos()) {
            token.ThrowIfCancellationRequested();
            if ((item.Attributes & FileAttributes.Hidden) != 0)
                continue;
            var id = GetIdentity(item.FullName, followLinks: false, out var links);
            var key = id is null
                ? $"{scope}|path:{item.CreationTimeUtc.Ticks:X}:{item.Name}"
                : links > 1 && item is not DirectoryInfo
                    ? $"{scope}|link:{id}:{item.Name}"
                    : $"{scope}|id:{id}";
            var type = "文件夹";
            if (item is FileInfo file && !types.TryGetValue(file.Extension, out type))
                types.Add(file.Extension, type = FileType(file.Extension));
            entries[key] = new DirectoryEntry(item.Name, item.FullName, item is DirectoryInfo,
                item is FileInfo f ? f.Length : 0, item.LastWriteTime, type);
        }
        return new DirectorySnapshot(entries);
    }

    static string FileType(string extension) {
        if (extension.Length == 0)
            return "文件";
        const uint typeName = 0x400, useFileAttributes = 0x10;
        if (OperatingSystem.IsWindows() && SHGetFileInfoW("item" + extension, FileAttributes.Normal,
                out var info, (uint)Marshal.SizeOf<ShellInfo>(), typeName | useFileAttributes) != 0 &&
            !string.IsNullOrEmpty(info.Type))
            return info.Type;
        return extension[1..].ToUpperInvariant() + " 文件";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SHGetFileInfoW(string path, FileAttributes attributes, out ShellInfo info, uint size, uint flags);

    // A watcher follows its directory handle, not necessarily the path after a rename.
    internal static string? RootIdentity(string path) => GetIdentity(path, followLinks: true, out _);

    static string? GetIdentity(string path, bool followLinks, out uint links) {
        links = 0;
        if (!OperatingSystem.IsWindows())
            return null;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        // Zero requested access: query metadata only, without opening the contents or blocking edits.
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open,
            followLinks ? backupSemantics : backupSemantics | openReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.IndexHigh == 0 && info.IndexLow == 0))
            return null;
        links = info.Links;
        return $"{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.Creation.dwHighDateTime:X8}{info.Creation.dwLowDateTime:X8}";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation {
        public uint Attributes;
        public FileTime Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security,
        FileMode disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
}
