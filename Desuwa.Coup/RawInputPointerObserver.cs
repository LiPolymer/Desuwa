using System.ComponentModel;
using System.Runtime.InteropServices;
using Desuwa.Coup.Native;
using static Desuwa.Coup.Native.NativeMethods;

namespace Desuwa.Coup;

internal sealed unsafe class RawInputPointerObserver
{
    const ushort GenericDesktopUsagePage = 0x01;
    const ushort MouseUsage = 0x02;

    volatile Registration? _registration;

    // The pump serializes registration changes with window teardown.
    internal void SetEnabled(nint hwnd, bool enabled, DesktopTreeSnapshot tree)
    {
        Registration? registration = _registration;
        if (enabled)
        {
            if (registration is null)
            {
                registration = new Registration(tree);
                Register(hwnd, RidevInputSink);
                _registration = registration;
            }
            else if (registration.Tree != tree)
            {
                _registration = registration with { Tree = tree };
            }
        }
        else if (registration is not null)
        {
            Register(0, RidevRemove);
            _registration = null;
        }
    }

    internal void Close()
    {
        if (_registration is null)
            return;

        _registration = null;
        Register(0, RidevRemove);
    }

    static void Register(nint hwnd, uint flags)
    {
        RawInputDevice device = new()
        {
            UsagePage = GenericDesktopUsagePage,
            Usage = MouseUsage,
            Flags = flags,
            Target = hwnd,
        };
        if (RegisterRawInputDevices(in device, 1, (uint)sizeof(RawInputDevice)) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal bool TryObserve(nint handle, out UnderlayPointerSample sample)
    {
        sample = default;
        if (_registration is not { } registration)
            return false;

        uint packetSize = (uint)sizeof(RawMouseInput);
        uint size = packetSize;
        RawMouseInput input;
        if (GetRawInputData(handle, RidInput, &input, ref size, (uint)sizeof(RawInputHeader)) != packetSize ||
            input.Header.Type != RimTypeMouse)
            return false;

        ref readonly RawMouse mouse = ref input.Mouse;
        int wheel = (mouse.ButtonFlags & RiMouseWheel) != 0 ? mouse.ButtonData : 0;
        bool moved = (mouse.Flags & MouseMoveAbsolute) != 0
            ? TrackAbsoluteMotion(registration, input.Header.Device, in mouse)
            : mouse.LastX != 0 || mouse.LastY != 0;
        if ((!moved && wheel == 0) || GetCursorPos(out NativePoint point) == 0)
            return false;

        if (!IsDesktopAtPoint(point, registration.Tree))
        {
            if (!registration.OverDesktop)
                return false;

            registration.OverDesktop = false;
            sample = new UnderlayPointerSample { HasExited = true };
            return true;
        }

        registration.OverDesktop = true;
        sample = new UnderlayPointerSample(new PixelPoint(point.X, point.Y), wheel);
        return true;
    }

    static bool TrackAbsoluteMotion(Registration registration, nint device, in RawMouse mouse)
    {
        AbsolutePosition position = new(mouse.LastX, mouse.LastY, (mouse.Flags & MouseVirtualDesktop) != 0);
        ref AbsolutePosition previous = ref CollectionsMarshal.GetValueRefOrAddDefault(
            registration.AbsolutePositions, device, out bool seen);
        // An absolute device can repeat its position on a button or horizontal-wheel report.
        bool moved = seen ? previous != position : mouse.ButtonFlags == 0;
        previous = position;
        return moved;
    }

    static bool IsDesktopAtPoint(NativePoint point, DesktopTreeSnapshot tree)
    {
        nint desktop = GetDesktopWindow();
        for (nint hit = WindowFromPoint(point); hit != 0 && hit != desktop; hit = GetAncestor(hit, GaParent))
        {
            if (hit == tree.ProgmanHwnd || hit == tree.DefViewHostHwnd ||
                hit == tree.ShellDefViewHwnd || hit == tree.WorkerWHwnd)
                return true;
        }
        return false;
    }

    sealed record Registration(DesktopTreeSnapshot Tree)
    {
        // Only the message thread touches the history; tree replacements keep the same history.
        public bool OverDesktop { get; set; }
        public Dictionary<nint, AbsolutePosition> AbsolutePositions { get; } = new();
    }

    readonly record struct AbsolutePosition(int X, int Y, bool VirtualDesktop);
}
