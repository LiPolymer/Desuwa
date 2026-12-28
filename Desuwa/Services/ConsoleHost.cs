using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Desuwa.Services;

/// <summary>
/// Manages console attachment for the WinExe host:
/// - Truly redirected stdout (pipe/file: IDE, <c>dotnet run</c>, test runners) is used directly without allocating a window.
/// - When launched from an existing terminal, attaches to the parent console (both Debug and Release).
/// - When <paramref name="allocateIfMissing"/> is true (Debug builds launched outside a terminal, e.g. Explorer),
///   allocates a new system default console window so terminal logs are always visible.
/// </summary>
internal static class ConsoleHost {
    const uint AttachParentProcess = unchecked((uint)-1);
    const int StdOutputHandle = -11;
    const uint EnableVirtualTerminalProcessing = 0x0004;
    const uint Utf8CodePage = 65001;
    const uint FileTypeDisk = 0x0001;
    const uint FileTypeChar = 0x0002;
    const uint FileTypePipe = 0x0003;

    internal static bool HasConsole { get; private set; }
    internal static bool SupportsAnsi { get; private set; }

    internal static bool EnsureConsole(bool allocateIfMissing) {
        if (!OperatingSystem.IsWindows()) {
            HasConsole = true;
            SupportsAnsi = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
            return true;
        }

        // Note: on Windows WinExe with no console, GetStdHandle(STD_OUTPUT_HANDLE) is 0 (FILE_TYPE_UNKNOWN),
        // which causes .NET's Console.IsOutputRedirected to return true falsely. Inspect the real handle type instead.
        if (IsStdoutRedirectedToPipeOrFile()) {
            HasConsole = true;
            SupportsAnsi = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
            return true;
        }

        bool attached = GetConsoleWindow() != nint.Zero || HasConsoleOutputHandle();
        if (!attached)
            attached = AttachConsole(AttachParentProcess);

        bool allocated = false;
        if (!attached && allocateIfMissing) {
            allocated = AllocConsole();
            attached = allocated;
        }

        if (!attached) {
            HasConsole = false;
            SupportsAnsi = false;
            return false;
        }

        ConfigureAttachedConsole(allocated);
        HasConsole = true;
        SupportsAnsi = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
        return true;
    }

    static bool IsStdoutRedirectedToPipeOrFile() {
        var handle = GetStdHandle(StdOutputHandle);
        if (handle == nint.Zero || handle == new nint(-1))
            return false;
        var type = GetFileType(handle);
        return type is FileTypePipe or FileTypeDisk;
    }

    static bool HasConsoleOutputHandle() {
        var handle = GetStdHandle(StdOutputHandle);
        if (handle == nint.Zero || handle == new nint(-1))
            return false;
        return GetFileType(handle) == FileTypeChar && GetConsoleMode(handle, out _);
    }

    internal static bool EnableVirtualTerminalIfPossible() {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
            return false;
        if (!OperatingSystem.IsWindows())
            return true;

        try {
            var handle = GetStdHandle(StdOutputHandle);
            if (handle == nint.Zero || handle == new nint(-1))
                return true;
            if (GetConsoleMode(handle, out var mode) && (mode & EnableVirtualTerminalProcessing) == 0)
                SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        } catch {
            // Best-effort only; redirected streams or non-console hosts ignore console mode calls.
        }
        return true;
    }

    static void ConfigureAttachedConsole(bool allocated) {
        try {
            SetConsoleOutputCP(Utf8CodePage);
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var stdout = Console.OpenStandardOutput();
            if (stdout != Stream.Null)
                Console.SetOut(new StreamWriter(stdout, utf8) { AutoFlush = true });
            var stderr = Console.OpenStandardError();
            if (stderr != Stream.Null)
                Console.SetError(new StreamWriter(stderr, utf8) { AutoFlush = true });
            if (allocated) {
                try { Console.Title = "Desuwa · Debug Log"; }
                catch { }
            }
            EnableVirtualTerminalIfPossible();
        } catch {
            // Console configuration must never prevent app startup.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleOutputCP(uint wCodePageID);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetFileType(nint hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleMode(nint hConsoleHandle, uint dwMode);
}
