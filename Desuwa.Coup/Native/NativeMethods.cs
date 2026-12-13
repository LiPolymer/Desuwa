using System.Runtime.InteropServices;

namespace Desuwa.Coup.Native;

internal static unsafe partial class NativeMethods
{
    internal const uint GaParent = 1;
    internal const uint SpawnWorkerMessage = 0x052C;
    internal const uint SmtoAbortIfHung = 0x0002;

    internal const int GwlStyle = -16;
    internal const int GwlExStyle = -20;
    internal const uint WsPopup = 0x80000000;
    internal const uint WsChild = 0x40000000;
    internal const uint WsCaption = 0x00C00000;
    internal const uint WsSysMenu = 0x00080000;
    internal const uint WsThickFrame = 0x00040000;
    internal const uint WsMinimizeBox = 0x00020000;
    internal const uint WsMaximizeBox = 0x00010000;
    internal const uint WsClipChildren = 0x02000000;
    internal const uint WsExDlgModalFrame = 0x00000001;
    internal const uint WsExTransparent = 0x00000020;
    internal const uint WsExToolWindow = 0x00000080;
    internal const uint WsExWindowEdge = 0x00000100;
    internal const uint WsExClientEdge = 0x00000200;
    internal const uint WsExStaticEdge = 0x00020000;
    internal const uint WsExAppWindow = 0x00040000;
    internal const uint WsExLayered = 0x00080000;
    internal const uint WsExNoRedirectionBitmap = 0x00200000;
    internal const uint WsExNoActivate = 0x08000000;

    internal const nint HwndTop = 0;
    internal const uint SwpNoSize = 0x0001;
    internal const uint SwpNoMove = 0x0002;
    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpFrameChanged = 0x0020;
    internal const uint SwpShowWindow = 0x0040;

    internal const uint MonitorInfoPrimary = 1;
    internal const int MdtEffectiveDpi = 0;
    internal const nint DpiAwarenessPerMonitorV2 = -4;
    internal const uint QdcOnlyActivePaths = 0x00000002;
    internal const uint DisplayConfigDeviceInfoGetSourceName = 1;
    internal const uint DisplayConfigDeviceInfoGetTargetName = 2;
    internal const int ErrorInsufficientBuffer = 122;

    internal const uint WmDestroy = 0x0002;
    internal const uint WmPaint = 0x000F;
    internal const uint WmClose = 0x0010;
    internal const uint WmEraseBkgnd = 0x0014;
    internal const uint WmSettingChange = 0x001A;
    internal const uint WmDisplayChange = 0x007E;
    internal const uint WmInput = 0x00FF;
    internal const uint WmCommand = 0x0111;
    internal const uint WmHotKey = 0x0312;
    internal const uint WmApp = 0x8000;
    internal const uint ModAlt = 0x0001;
    internal const uint ModControl = 0x0002;
    internal const uint ModShift = 0x0004;
    internal const uint ModNoRepeat = 0x4000;

    internal const uint RimInput = 0;
    internal const uint RimTypeMouse = 0;
    internal const uint RidInput = 0x10000003;
    internal const uint RidevRemove = 0x0001;
    internal const uint RidevInputSink = 0x0100;
    internal const ushort MouseMoveAbsolute = 0x0001;
    internal const ushort MouseVirtualDesktop = 0x0002;
    internal const ushort RiMouseWheel = 0x0400;

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint FindWindowExW(nint parent, nint childAfter, string? className, string? windowName);

    [LibraryImport("user32.dll")]
    internal static partial int GetClassNameW(nint hwnd, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    internal static partial int IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial int GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    internal static partial nint GetDesktopWindow();

    [LibraryImport("user32.dll")]
    internal static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    internal static partial int GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    internal static partial nint WindowFromPoint(NativePoint point);

    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    internal static partial nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [LibraryImport("user32.dll")]
    internal static partial int IsWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial nint GetWindowDpiAwarenessContext(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial int AreDpiAwarenessContextsEqual(nint first, nint second);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint GetWindowLongW(nint hwnd, int index);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint SetWindowLongW(nint hwnd, int index, uint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint SetParent(nint hwnd, nint parent);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, in int value, uint size);

    [LibraryImport("user32.dll")]
    internal static partial nint BeginPaint(nint hwnd, out PaintStruct paint);

    [LibraryImport("user32.dll")]
    internal static partial int EndPaint(nint hwnd, in PaintStruct paint);

    [LibraryImport("gdi32.dll")]
    internal static partial int PatBlt(nint hdc, int x, int y, int width, int height, uint rop);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int EnumDisplayMonitors(nint hdc, nint clipRect,
        delegate* unmanaged[Stdcall]<nint, nint, NativeRect*, nint, int> callback, nint data);

    [LibraryImport("user32.dll")]
    internal static partial int GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);

    [LibraryImport("shcore.dll")]
    internal static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll")]
    internal static partial int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [LibraryImport("user32.dll")]
    internal static partial int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, DisplayConfigPathInfo* pathArray,
        ref uint numModeInfoArrayElements, DisplayConfigModeInfo* modeInfoArray, nint currentTopologyId);

    [LibraryImport("user32.dll")]
    internal static partial int DisplayConfigGetDeviceInfo(DisplayConfigDeviceInfoHeader* requestPacket);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int MapWindowPoints(nint from, nint to, NativeRect* rect, uint pointCount);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("kernel32.dll")]
    internal static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial ushort RegisterClassW(in WindowClass windowClass);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int UnregisterClassW(string className, nint instance);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial nint CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    internal static partial nint DefWindowProcW(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    internal static partial int GetMessageW(out NativeMessage message, nint hwnd, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll")]
    internal static partial nint DispatchMessageW(in NativeMessage message);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    internal static partial int RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll")]
    internal static partial int UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int RegisterRawInputDevices(in RawInputDevice devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    internal static partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);
}
