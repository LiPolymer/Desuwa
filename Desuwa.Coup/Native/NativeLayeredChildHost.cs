using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup.Native;

internal static unsafe class NativeLayeredChildHost
{
    const string ClassName = "Desuwa.Coup.NativeLayeredChildHost";
    const uint LwaAlpha = 0x00000002;
    const uint DwmwaRedirectionBitmapAlpha = 39;
    const uint Blackness = 0x00000042;
    const uint CsRedrawOnResize = 0x0003;
    static readonly Lazy<nint> Instance = new(RegisterWindowClass);

    internal static nint Create(nint parent, nint dpiContext, bool compositionChild)
    {
        nint instance = Instance.Value;
        nint previousDpi = SetThreadDpiAwarenessContext(dpiContext);
        if (previousDpi == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        nint hwnd;
        try
        {
            // A composition child draws separately; keep the wrapper's own bitmap paintable behind it.
            uint style = compositionChild ? WsChild : WsChild | WsClipChildren;
            hwnd = CreateWindowExW(WsExLayered, ClassName, string.Empty, style, 0, 0, 1, 1, parent, 0, instance, 0);
            if (hwnd == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpi);
        }

        try
        {
            // Initialize the layered child without a color key or per-pixel USER32 hit testing.
            if (SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            if (compositionChild)
            {
                // Keep the layered redirection surface, but let DWM blend its cleared BGRA pixels.
                int enabled = 1;
                int hr = DwmSetWindowAttribute(hwnd, DwmwaRedirectionBitmapAlpha, in enabled, sizeof(int));
                if (hr < 0)
                    throw new Win32Exception(hr, $"DwmSetWindowAttribute(DWMWA_REDIRECTIONBITMAP_ALPHA): 0x{hr:X8}");
            }
            return hwnd;
        }
        catch (Win32Exception)
        {
            Destroy(hwnd);
            throw;
        }
    }

    internal static void Destroy(nint hwnd)
    {
        if (hwnd != 0 && IsWindow(hwnd) != 0 && DestroyWindow(hwnd) == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (IsWindow(hwnd) != 0)
                throw new Win32Exception(error);
        }
    }

    static nint RegisterWindowClass()
    {
        nint instance = GetModuleHandleW(null);
        if (instance == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        fixed (char* name = ClassName)
        {
            WindowClass windowClass = new()
            {
                Style = CsRedrawOnResize,
                ClassName = name,
                Instance = instance,
                WindowProc = &WindowProc,
            };
            if (RegisterClassW(in windowClass) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        return instance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (message == WmEraseBkgnd)
            return 1;
        if (message == WmPaint)
        {
            nint hdc = BeginPaint(hwnd, out PaintStruct paint);
            NativeRect rect = paint.PaintRect;
            // BLACKNESS is the constant-zero raster operation, including alpha on BGRA.
            if (hdc != 0)
            {
                if (rect.Right > rect.Left && rect.Bottom > rect.Top)
                    PatBlt(hdc, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, Blackness);
                EndPaint(hwnd, in paint);
            }
            return 0;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }
}
