using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Microsoft.Win32.SafeHandles;

namespace Desuwa.CorePlugin.Sources.Files;

[SupportedOSPlatform("windows")]
internal static class ShellFiles {
    static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    internal static void Open(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    internal static void Copy(string[] paths, bool cut) {
        if (paths.Length == 0)
            return;
        var folder = Path.GetDirectoryName(Source(paths[0]))!;
        ShellMenu.ClipboardCommand(GetActiveWindow(), folder, paths, cut ? "cut" : "copy");
    }

    internal static void Paste(TopLevel owner, string folder) =>
        ShellMenu.ClipboardCommand(Handle(owner), Path.GetFullPath(folder), [], "paste");

    internal static void Delete(TopLevel owner, string[] paths) {
        if (paths.Length == 0)
            return;
        var hwnd = Handle(owner);
        var selection = paths.Length == 1 ? $"“{Path.GetFileName(Source(paths[0]))}”" : $"这 {paths.Length} 个项目";
        // Windows can suppress the normal Recycle Bin prompt. Keep the Shell's
        // separate warning enabled for media/items that cannot be recycled.
        const uint yesNo = 4, warning = 0x30, defaultNo = 0x100;
        if (MessageBox(hwnd, $"确定要将{selection}移到回收站吗？", "删除", yesNo | warning | defaultNo) != 6)
            return;
        const uint recycleOnDelete = 0x00080000;
        Perform(hwnd, paths, recycleOnDelete, (operation, item) => operation.DeleteItem(item, 0));
    }

    internal static void Rename(TopLevel owner, string path, string name) {
        if (string.IsNullOrWhiteSpace(name) || name[^1] is '.' or ' ' || name.IndexOfAny(InvalidNameChars) >= 0)
            throw new ArgumentException("请输入有效的文件名，不能包含路径或以空格、句点结尾。");
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³')))
            throw new ArgumentException("不能使用 Windows 保留的设备名称。");
        path = Source(path);
        if (Path.GetFileName(path) != name)
            Perform(Handle(owner), [path], 0, (operation, item) => operation.RenameItem(item, name, 0));
    }

    internal static void Transfer(TopLevel owner, string[] paths, string folder, DragDropEffects effect) {
        if (paths.Length == 0)
            return;
        if (effect is not (DragDropEffects.Copy or DragDropEffects.Move))
            throw new ArgumentException("请选择复制或移动。");
        var hwnd = Handle(owner);
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        // PerformOperations is synchronous. Keep network IO, Shell progress and
        // conflict dialogs off the drag source's modal OLE loop and our UI STA.
        var worker = new Thread(() => {
            try {
                Ensure(OleInitialize(0));
                try {
                    CheckDestination(paths, folder);
                    var destination = Item(folder);
                    try {
                        Perform(hwnd, paths, 0, (operation, item) => effect == DragDropEffects.Move
                            ? operation.MoveItem(item, destination, null, 0)
                            : operation.CopyItem(item, destination, null, 0));
                    } finally {
                        Marshal.ReleaseComObject(destination);
                    }
                } finally {
                    OleUninitialize();
                }
            } catch (Exception error) when (error is IOException or ArgumentException or COMException or
                Win32Exception or UnauthorizedAccessException or InvalidOperationException) {
                MessageBox(hwnd, error.Message, effect == DragDropEffects.Move ? "移动失败" : "复制失败", 0x10);
            }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    static string Source(string path) {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("需要完整的文件路径。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetFileName(full).Length == 0)
            throw new ArgumentException("不能对根目录执行此操作。");
        return full;
    }

    static void CheckDestination(string[] paths, string folder) {
        if (!File.GetAttributes(folder).HasFlag(FileAttributes.Directory))
            throw new IOException("目标不是文件夹。");
        var destination = FinalDirectory(folder);
        string? previous = null;
        string? resolved = null;
        foreach (var path in paths) {
            var source = Source(path);
            var parent = Path.GetDirectoryName(source)!;
            CheckPath(parent, source, folder);
            // Resolve junctions and mapped paths once per source folder, not
            // once per file. Do not dereference the selected link itself.
            if (parent != previous) {
                resolved = FinalDirectory(parent);
                previous = parent;
            }
            CheckPath(resolved!, Path.Join(resolved, Path.GetFileName(source)), destination);
        }
    }

    static void CheckPath(string parent, string source, string target) {
        if (parent.Equals(target, StringComparison.OrdinalIgnoreCase))
            throw new IOException("源文件夹与目标文件夹相同。");
        if (target.StartsWith(source, StringComparison.OrdinalIgnoreCase) &&
            (target.Length == source.Length || target[source.Length] is '\\' or '/'))
            throw new IOException("不能将文件夹复制或移动到它自身或其子文件夹中。");
    }

    static string FinalDirectory(string path) {
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, backupSemantics, 0);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer = new StringBuilder(260);
        while (true) {
            var length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
            if (length == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (length < buffer.Capacity)
                return Path.TrimEndingDirectorySeparator(buffer.ToString());
            buffer.EnsureCapacity(length + 1);
        }
    }

    // Queue the entire selection before touching disk. Default Shell conflict,
    // elevation, progress, skip and cancellation UI must remain enabled.
    static void Perform(nint hwnd, string[] paths, uint flags, Func<IFileOperation, IShellItem, int> queue) {
        const uint allowUndo = 0x40, noConnectedElements = 0x2000, wantNukeWarning = 0x4000, addUndoRecord = 0x20000000;
        var operation = (IFileOperation)new FileOperation();
        try {
            Ensure(operation.SetOwnerWindow(hwnd));
            Ensure(operation.SetOperationFlags(flags | allowUndo | noConnectedElements | wantNukeWarning | addUndoRecord));
            foreach (var path in paths) {
                var item = Item(Source(path));
                try {
                    Ensure(queue(operation, item));
                } finally {
                    Marshal.ReleaseComObject(item);
                }
            }
            Finish(operation.PerformOperations());
        } finally {
            Marshal.ReleaseComObject(operation);
        }
    }

    internal static nint Handle(TopLevel owner) => owner.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != 0
        ? hwnd : throw new InvalidOperationException("窗口句柄不可用。");

    internal static IShellItem Item(string path) {
        var iid = typeof(IShellItem).GUID;
        Ensure(SHCreateItemFromParsingName(path, 0, in iid, out var item));
        return item;
    }

    internal static void Finish(int hr) {
        // E_ABORT, ERROR_CANCELLED, COPYENGINE_E_USER_CANCELLED
        if ((uint)hr is not (0x80004004 or 0x800704C7 or 0x80270000))
            Ensure(hr);
    }

    internal static void Ensure(int hr) {
        if (hr < 0)
            throw new COMException(Marshal.GetExceptionForHR(hr)?.Message, hr);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem {
        [PreserveSig] int BindToHandler(nint binding, in Guid handler, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    class FileOperation { }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint hwnd);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        [PreserveSig] int RenameItems(nint items, nint name);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        [PreserveSig] int MoveItems(nint items, IShellItem destination);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        [PreserveSig] int CopyItems(nint items, IShellItem destination);
        [PreserveSig] int DeleteItem(IShellItem item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(IShellItem destination, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint binding, in Guid iid, out IShellItem item);
    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("user32.dll")] static extern nint GetActiveWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(nint hwnd, string message, string caption, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, int capacity, uint flags);
}
