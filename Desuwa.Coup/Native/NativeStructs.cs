using System.Runtime.InteropServices;

namespace Desuwa.Coup.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public NativeRect(PixelRect rect) => (Left, Top, Right, Bottom) = (rect.Left, rect.Top, rect.Right, rect.Bottom);

    public readonly PixelRect ToPixelRect() => new(Left, Top, Right, Bottom);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MonitorInfoEx
{
    public uint Size;
    public NativeRect Monitor;
    public NativeRect WorkArea;
    public uint Flags;
    public fixed char DeviceName[32];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WindowClass
{
    public uint Style;
    public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> WindowProc;
    public int ClassExtra;
    public int WindowExtra;
    public nint Instance;
    public nint Icon;
    public nint Cursor;
    public nint Background;
    public char* MenuName;
    public char* ClassName;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeMessage
{
    public nint Hwnd;
    public uint Id;
    public nuint WParam;
    public nint LParam;
    public uint Time;
    public int X;
    public int Y;
    public uint Private;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PaintStruct
{
    public nint Hdc;
    public int Erase;
    public NativeRect PaintRect;
    public int Restore;
    public int IncUpdate;
    public fixed byte Reserved[32];
}

[StructLayout(LayoutKind.Sequential)]
internal struct RawInputDevice
{
    public ushort UsagePage;
    public ushort Usage;
    public uint Flags;
    public nint Target;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RawInputHeader
{
    public uint Type;
    public uint Size;
    public nint Device;
    public nuint WParam;
}

// RAWMOUSE's ULONG-aligned button union starts at byte 4 on both x86 and x64.
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct RawMouse
{
    [FieldOffset(0)] public ushort Flags;
    [FieldOffset(4)] public ushort ButtonFlags;
    [FieldOffset(6)] public short ButtonData;
    [FieldOffset(12)] public int LastX;
    [FieldOffset(16)] public int LastY;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RawMouseInput
{
    public RawInputHeader Header;
    public RawMouse Mouse;
}
