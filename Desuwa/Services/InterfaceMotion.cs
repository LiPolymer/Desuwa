using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.Services;

internal static class InterfaceMotion {
    const uint GetClientAreaAnimation = 0x1042;
    const uint SettingChange = 0x001A;

    // Sample at startup and on preference notifications, never on a frame tick.
    internal static void Bind(Window window, ExperienceSettings preferences) {
        void Refresh() => Motion.SetEnabled(preferences.InterfaceAnimations &&
            (!OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out bool enabled, 0) || enabled));

        void Changed(object? sender, PropertyChangedEventArgs args) {
            if (args.PropertyName == nameof(ExperienceSettings.InterfaceAnimations)) Refresh();
        }

        nint Message(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled) {
            if (message == SettingChange) Refresh();
            return 0;
        }

        Refresh();
        preferences.PropertyChanged += Changed;
        if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(window, Message);
        window.Closed += (_, _) => {
            preferences.PropertyChanged -= Changed;
            if (OperatingSystem.IsWindows()) Win32Properties.RemoveWndProcHookCallback(window, Message);
        };
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfo(uint action, uint parameter, out bool value, uint flags);
}
