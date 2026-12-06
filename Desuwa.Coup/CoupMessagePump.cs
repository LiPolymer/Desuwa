using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Desuwa.Coup.Native;
using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

internal sealed unsafe class CoupMessagePump : IDisposable
{
    const int PanicHotKeyId = 1;
    const uint StopMessage = WmApp + 1;

    [ThreadStatic] static CoupMessagePump? _current;

    readonly Thread _thread;
    readonly RawInputPointerObserver _pointerObserver = new();
    nint _window;
    uint _taskbarCreatedMessage;
    volatile bool _hotKeyRegistered;

    internal CoupMessagePump(HotKeySpec? hotKey)
    {
        TaskCompletionSource ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(hotKey, ready)) { IsBackground = true, Name = "Desuwa.Coup messages" };
        _thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    internal bool IsPanicHotKeyRegistered { get => _hotKeyRegistered; }

    internal event EventHandler? TaskbarCreated;
    internal event EventHandler? DisplayChanged;
    internal event EventHandler? SettingChanged;
    internal event EventHandler? PanicHotKeyPressed;
    internal event EventHandler<UnderlayPointerSample>? PointerObserved;

    internal void SetPointerObserverEnabled(bool enabled, DesktopTreeSnapshot tree)
    {
        // Win32 registration is process-wide; serialize changes with window teardown.
        lock (_pointerObserver)
        {
            ObjectDisposedException.ThrowIf(_window == 0, this);
            _pointerObserver.SetEnabled(_window, enabled, tree);
        }
    }

    public void Dispose()
    {
        IntPtr hwnd = Volatile.Read(ref _window);
        if (hwnd != 0 && PostMessageW(hwnd, StopMessage, 0, 0) == 0 && Volatile.Read(ref _window) == hwnd)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        if (Thread.CurrentThread != _thread)
            _thread.Join();
    }

    void Run(HotKeySpec? hotKey, TaskCompletionSource ready)
    {
        _current = this;
        try
        {
            // The HWND retains this DPI context for its window procedure.
            using MonitorTopologyManager.PhysicalDpiScope dpi = new();

            _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
            if (_taskbarCreatedMessage == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            IntPtr instance = GetModuleHandleW(null);
            if (instance == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            string className = $"Desuwa.Coup.Messages.{GetCurrentThreadId()}";
            fixed (char* name = className)
            {
                WindowClass windowClass = new WindowClass { ClassName = name, Instance = instance, WindowProc = &WindowProc };
                if (RegisterClassW(in windowClass) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            try
            {
                // Hidden top-level window: message-only windows don't get Shell broadcasts.
                IntPtr hwnd = CreateWindowExW(0, className, string.Empty, WsPopup, 0, 0, 0, 0, 0, 0, instance, 0);
                if (hwnd == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());

                Volatile.Write(ref _window, hwnd);
                if (hotKey is { } spec)
                    _hotKeyRegistered = RegisterHotKey(hwnd, PanicHotKeyId, spec.Modifiers | ModNoRepeat, spec.VirtualKey) != 0;

                ready.SetResult();
                while (GetMessageW(out NativeMessage message, 0, 0, 0) > 0)
                    DispatchMessageW(in message);
            }
            finally
            {
                if (_window != 0)
                    CloseWindow(_window);
                UnregisterClassW(className, instance);
            }
        }
        catch (Exception ex) when (ready.TrySetException(ex))
        {
            // Propagate startup failures to the coordinator constructor.
        }
        finally
        {
            _current = null;
        }
    }

    void CloseWindow(nint hwnd)
    {
        try
        {
            lock (_pointerObserver)
            {
                Volatile.Write(ref _window, 0);
                _pointerObserver.Close();
            }
        }
        catch (Win32Exception ex)
        {
            TraceMessageError(WmClose, ex);
        }

        if (_hotKeyRegistered)
        {
            UnregisterHotKey(hwnd, PanicHotKeyId);
            _hotKeyRegistered = false;
        }

        DestroyWindow(hwnd);
    }

    void OnPointerInput(nint hwnd, nuint wParam, nint lParam)
    {
        EventHandler<UnderlayPointerSample>? notification = PointerObserved;
        UnderlayPointerSample sample;
        try
        {
            if (notification is null || !_pointerObserver.TryObserve(lParam, out sample))
                return;
        }
        finally
        {
            // Foreground raw input needs native cleanup even when we discard the packet.
            if ((wParam & 0xFF) == RimInput)
                DefWindowProcW(hwnd, WmInput, wParam, lParam);
        }

        notification.Invoke(this, sample);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            CoupMessagePump pump = _current!;
            switch (message)
            {
                case StopMessage or WmClose:
                    pump.CloseWindow(hwnd);
                    return 0;
                case WmDestroy:
                    PostQuitMessage(0);
                    return 0;
                case WmInput:
                    pump.OnPointerInput(hwnd, wParam, lParam);
                    return 0;
            }

            EventHandler? notification = message switch
            {
                WmDisplayChange => pump.DisplayChanged,
                WmSettingChange => pump.SettingChanged,
                WmHotKey when wParam == PanicHotKeyId => pump.PanicHotKeyPressed,
                _ when message == pump._taskbarCreatedMessage => pump.TaskbarCreated,
                _ => null,
            };

            if (notification is null)
                return DefWindowProcW(hwnd, message, wParam, lParam);

            notification.Invoke(pump, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            TraceMessageError(message, ex);
        }

        return 0;
    }

    static void TraceMessageError(uint message, Exception exception)
    {
        try
        {
            Trace.TraceError("Desuwa.Coup message 0x{0:X}: {1}", message, exception);
        }
        catch (Exception)
        {
            // A user trace listener must not unwind through the window procedure either.
        }
    }
}
