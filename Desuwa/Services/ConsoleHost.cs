using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Desuwa.Services;

/// <summary>
/// Configures terminal output for Desuwa:
/// - Debug builds use <c>OutputType=Exe</c>, so Windows natively hands them to the system's default terminal when launched outside a console.
/// - Release builds use <c>OutputType=WinExe</c>; when launched from a terminal, this attaches to the parent console without opening a new window.
/// - Redirected stdout (IDE, <c>dotnet run</c>, pipes, test runners) is used directly.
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

    internal static bool EnsureConsole() {
        if (!OperatingSystem.IsWindows()) {
            HasConsole = true;
            return true;
        }

        if (IsStdoutRedirectedToPipeOrFile()) {
            HasConsole = true;
            return true;
        }

        bool alreadyHasConsole = GetConsoleWindow() != nint.Zero || HasConsoleOutputHandle();
        bool attachedToParent = !alreadyHasConsole && AttachConsole(AttachParentProcess);

        if (!alreadyHasConsole && !attachedToParent) {
            HasConsole = false;
            return false;
        }

        ConfigureConsole(rebindStreams: attachedToParent);
        HasConsole = true;
        return true;
    }

    static bool IsStdoutRedirectedToPipeOrFile() {
        var handle = GetStdHandle(StdOutputHandle);
        if (handle == nint.Zero || handle == new nint(-1))
            return false;
        return GetFileType(handle) is FileTypePipe or FileTypeDisk;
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

    static void ConfigureConsole(bool rebindStreams) {
        try {
            SetConsoleOutputCP(Utf8CodePage);
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            if (rebindStreams) {
                var stdout = Console.OpenStandardOutput();
                if (stdout != Stream.Null)
                    Console.SetOut(new StreamWriter(stdout, utf8) { AutoFlush = true });
                var stderr = Console.OpenStandardError();
                if (stderr != Stream.Null)
                    Console.SetError(new StreamWriter(stderr, utf8) { AutoFlush = true });
            } else {
                Console.OutputEncoding = utf8;
            }
            EnableVirtualTerminalIfPossible();
        } catch {
            // Console configuration must never prevent app startup.
        }
    }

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
