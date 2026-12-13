using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using static Desuwa.CorePlugin.Sources.Files.ShellFiles;

namespace Desuwa.CorePlugin.Sources.Files;

[SupportedOSPlatform("windows")]
internal static class ShellMenu {
    static readonly Guid FolderObject = new("3981e224-f559-11d3-8e3a-00c04f6837d5"); // BHID_SFObject
    static readonly Guid ItemMenu = new("3981e225-f559-11d3-8e3a-00c04f6837d5"); // BHID_SFUIObject
    const uint First = 1;

    internal static void Show(TopLevel owner, string folder, string[] paths, PixelPoint point, Action rename) {
        var hwnd = Handle(owner);
        var context = Context(hwnd, folder, paths);
        try {
            ShowMenu(owner, hwnd, context, paths, point, rename);
        } finally {
            Marshal.ReleaseComObject(context);
        }
    }

    // Let the Shell provide the clipboard data object, preferred drop effect and
    // cut completion protocol. Paste targets the folder item, not its background.
    internal static void ClipboardCommand(nint hwnd, string folder, string[] paths, string verb) {
        var context = paths.Length == 0 ? Bind<IContextMenu>(folder, ItemMenu) : Context(hwnd, folder, paths);
        try {
            var command = new Command { Size = Marshal.SizeOf<Command>(), Owner = hwnd, Show = 1 };
            command.Verb = Marshal.StringToCoTaskMemAnsi(verb);
            try {
                Finish(context.InvokeCommand(ref command));
            } finally {
                Marshal.FreeCoTaskMem(command.Verb);
            }
        } finally {
            Marshal.ReleaseComObject(context);
        }
    }

    static T Bind<T>(string path, Guid handler) {
        var item = Item(path);
        try {
            var iid = typeof(T).GUID;
            Ensure(item.BindToHandler(0, in handler, in iid, out var result));
            return (T)result;
        } finally {
            Marshal.ReleaseComObject(item);
        }
    }

    static IContextMenu Context(nint hwnd, string folder, string[] paths) {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var parent = Bind<IShellFolder>(folder, FolderObject);
        var children = new nint[paths.Length];
        try {
            var iid = typeof(IContextMenu).GUID;
            if (paths.Length == 0) {
                Ensure(parent.CreateViewObject(hwnd, in iid, out var background));
                return background;
            }
            // GetUIObjectOf needs child PIDLs relative to this exact parent.
            for (var i = 0; i < paths.Length; i++) {
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths[i]));
                if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("所选项目必须属于同一文件夹。");
                Ensure(parent.ParseDisplayName(hwnd, 0, Path.GetFileName(path), 0, out children[i], 0));
            }
            Ensure(parent.GetUIObjectOf(hwnd, children.Length, children, in iid, 0, out var selection));
            return selection;
        } finally {
            foreach (var child in children)
                Marshal.FreeCoTaskMem(child);
            Marshal.ReleaseComObject(parent);
        }
    }

    static void ShowMenu(TopLevel owner, nint hwnd, IContextMenu context, string[] paths, PixelPoint point, Action rename) {
        var menu = CreatePopupMenu();
        if (menu == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            const uint returnCommand = 0x100, rightButton = 2, canRename = 0x10, extendedVerbs = 0x100;
            uint flags = paths.Length == 1 ? canRename : 0;
            if (GetKeyState(0x10) < 0)
                flags |= extendedVerbs;
            Ensure(context.QueryContextMenu(menu, 0, First, 0x7fff, flags));
            var menu3 = context as IContextMenu3;
            var menu2 = menu3 == null ? context as IContextMenu2 : null;
            nint Hook(nint window, uint message, nint w, nint l, ref bool handled) {
                // WM_INITMENUPOPUP, WM_DRAWITEM, WM_MEASUREITEM, WM_MENUCHAR
                if (message is not (0x117 or 0x2b or 0x2c or 0x120))
                    return 0;
                if (menu3 != null) {
                    handled = menu3.HandleMenuMsg2(message, w, l, out var result) == 0;
                    return result;
                }
                if (menu2 != null && message != 0x120)
                    handled = menu2.HandleMenuMsg(message, w, l) == 0;
                return 0;
            }
            uint selected;
            Win32Properties.AddWndProcHookCallback(owner, Hook);
            try {
                selected = TrackPopupMenuEx(menu, returnCommand | rightButton, point.X, point.Y, hwnd, 0);
            } finally {
                Win32Properties.RemoveWndProcHookCallback(owner, Hook);
            }
            if (selected == 0)
                return;
            var offset = selected - First;
            if (paths.Length != 0) {
                // Explorer normally asks its IShellView to begin label editing.
                const uint verbW = 4;
                var text = new StringBuilder(128);
                if (context.GetCommandString(offset, verbW, 0, text, (uint)text.Capacity) == 0) {
                    var verb = text.ToString();
                    if (verb.Equals("rename", StringComparison.OrdinalIgnoreCase)) {
                        rename();
                        return;
                    }
                    if (verb.Equals("delete", StringComparison.OrdinalIgnoreCase)) {
                        Delete(owner, paths);
                        return;
                    }
                }
            }
            const uint unicode = 0x4000, pointValid = 0x20000000, shift = 0x10000000, control = 0x40000000;
            var command = new Command {
                Size = Marshal.SizeOf<Command>(), Mask = unicode | pointValid, Owner = hwnd, Show = 1,
                Verb = (nint)offset, VerbW = (nint)offset, X = point.X, Y = point.Y
            };
            if (GetKeyState(0x10) < 0)
                command.Mask |= shift;
            if (GetKeyState(0x11) < 0)
                command.Mask |= control;
            Finish(context.InvokeCommand(ref command));
        } finally {
            DestroyMenu(menu);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct Command {
        public int Size;
        public uint Mask;
        public nint Owner, Verb, Parameters, Directory;
        public int Show, HotKey;
        public nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        public int X, Y;
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder {
        [PreserveSig] int ParseDisplayName(nint hwnd, nint binding, [MarshalAs(UnmanagedType.LPWStr)] string name,
            nint eaten, out nint child, nint attributes);
        [PreserveSig] int EnumObjects(nint hwnd, uint flags, out nint enumerator);
        [PreserveSig] int BindToObject(nint child, nint binding, in Guid iid, out nint result);
        [PreserveSig] int BindToStorage(nint child, nint binding, in Guid iid, out nint result);
        [PreserveSig] int CompareIDs(nint flags, nint left, nint right);
        [PreserveSig] int CreateViewObject(nint hwnd, in Guid iid, out IContextMenu context);
        [PreserveSig] int GetAttributesOf(int count, nint children, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(nint hwnd, int count,
            [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1, ArraySubType = UnmanagedType.SysInt)] nint[] children, in Guid iid,
            nint reserved, out IContextMenu context);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Command command);
        [PreserveSig] int GetCommandString(nuint command, uint type, nint reserved, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, uint length);
    }

    // COM interop requires inherited vtable entries to be redeclared in order.
    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2 : IContextMenu {
        [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] new int InvokeCommand(ref Command command);
        [PreserveSig] new int GetCommandString(nuint command, uint type, nint reserved, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, uint length);
        [PreserveSig] int HandleMenuMsg(uint message, nint w, nint l);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3 : IContextMenu2 {
        [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] new int InvokeCommand(ref Command command);
        [PreserveSig] new int GetCommandString(nuint command, uint type, nint reserved, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, uint length);
        [PreserveSig] new int HandleMenuMsg(uint message, nint w, nint l);
        [PreserveSig] int HandleMenuMsg2(uint message, nint w, nint l, out nint result);
    }

    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
}
