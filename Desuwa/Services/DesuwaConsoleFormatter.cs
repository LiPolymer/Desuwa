using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Desuwa.Services;

/// <summary>
/// High-readability ANSI console log formatter for Debug / terminal runs:
/// dim timestamp, colored level badge, compact cyan category, lavender scopes, and indented exception traces.
/// Automatically enables Windows Virtual Terminal processing and respects <c>NO_COLOR</c>.
/// </summary>
internal sealed class DesuwaConsoleFormatter() : ConsoleFormatter(FormatterName) {
    internal const string FormatterName = "desuwa";

    const string Reset = "\x1b[0m";
    const string DimGray = "\x1b[38;2;128;134;145m";
    const string PipeColor = "\x1b[38;2;86;92;104m";
    const string CategoryColor = "\x1b[38;2;125;227;227m";
    const string ScopeColor = "\x1b[38;2;214;156;226m";
    const string ExceptionColor = "\x1b[38;2;196;160;160m";

    const string TraceBadge = "\x1b[38;2;140;146;158mTRC\x1b[0m";
    const string DebugBadge = "\x1b[38;2;122;162;247mDBG\x1b[0m";
    const string InfoBadge = "\x1b[1;38;2;115;218;145mINF\x1b[0m";
    const string WarnBadge = "\x1b[1;38;2;224;175;104mWRN\x1b[0m";
    const string ErrorBadge = "\x1b[1;97;48;2;192;57;43mERR\x1b[0m";
    const string CritBadge = "\x1b[1;30;48;2;255;92;92mCRT\x1b[0m";

    static readonly bool UseAnsi = InitAnsiSupport();

    public override void Write<TState>(
        in LogEntry<TState> logEntry,
        IExternalScopeProvider? scopeProvider,
        TextWriter textWriter) {
        var message = logEntry.Formatter(logEntry.State, logEntry.Exception);
        if (string.IsNullOrEmpty(message) && logEntry.Exception == null)
            return;

        var time = DateTimeOffset.Now.ToString("HH:mm:ss.fff");
        var category = ShortenCategory(logEntry.Category);

        if (UseAnsi) {
            textWriter.Write(DimGray);
            textWriter.Write(time);
            textWriter.Write(PipeColor);
            textWriter.Write(" | ");
            textWriter.Write(FormatLevelAnsi(logEntry.LogLevel));
            textWriter.Write(PipeColor);
            textWriter.Write(" | ");
            textWriter.Write(CategoryColor);
            textWriter.Write(category.PadRight(22));
            textWriter.Write(PipeColor);
            textWriter.Write(" | ");
            textWriter.Write(Reset);

            scopeProvider?.ForEachScope(static (scope, state) => {
                if (scope == null) return;
                state.Write(ScopeColor);
                state.Write(scope);
                state.Write(PipeColor);
                state.Write(" => ");
                state.Write(Reset);
            }, textWriter);

            textWriter.Write(message);
            textWriter.WriteLine();

            if (logEntry.Exception != null) {
                textWriter.Write(ExceptionColor);
                WriteIndented(textWriter, logEntry.Exception.ToString());
                textWriter.Write(Reset);
            }
        } else {
            textWriter.Write(time);
            textWriter.Write(" | ");
            textWriter.Write(FormatLevelPlain(logEntry.LogLevel));
            textWriter.Write(" | ");
            textWriter.Write(category.PadRight(22));
            textWriter.Write(" | ");

            scopeProvider?.ForEachScope(static (scope, state) => {
                if (scope == null) return;
                state.Write(scope);
                state.Write(" => ");
            }, textWriter);

            textWriter.WriteLine(message);
            if (logEntry.Exception != null)
                WriteIndented(textWriter, logEntry.Exception.ToString());
        }
    }

    internal static string ShortenCategory(string category) {
        if (string.IsNullOrEmpty(category))
            return "Desuwa";
        const string servicesPrefix = "Desuwa.Services.";
        const string vmPrefix = "Desuwa.ViewModels.";
        const string viewsPrefix = "Desuwa.Views.";
        if (category.StartsWith(servicesPrefix, StringComparison.Ordinal))
            return category[servicesPrefix.Length..];
        if (category.StartsWith(vmPrefix, StringComparison.Ordinal))
            return category[vmPrefix.Length..];
        if (category.StartsWith(viewsPrefix, StringComparison.Ordinal))
            return category[viewsPrefix.Length..];
        return category;
    }

    static string FormatLevelAnsi(LogLevel level) => level switch {
        LogLevel.Trace => TraceBadge,
        LogLevel.Debug => DebugBadge,
        LogLevel.Information => InfoBadge,
        LogLevel.Warning => WarnBadge,
        LogLevel.Error => ErrorBadge,
        LogLevel.Critical => CritBadge,
        _ => InfoBadge
    };

    static string FormatLevelPlain(LogLevel level) => level switch {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "INF"
    };

    static void WriteIndented(TextWriter writer, string text) {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) {
            writer.Write("    ");
            writer.WriteLine(line);
        }
    }

    static bool InitAnsiSupport() {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
            return false;
        if (OperatingSystem.IsWindows())
            TryEnableWindowsVirtualTerminal();
        return true;
    }

    static void TryEnableWindowsVirtualTerminal() {
        const int stdOutputHandle = -11;
        const uint enableVirtualTerminalProcessing = 0x0004;
        try {
            var handle = GetStdHandle(stdOutputHandle);
            if (handle == nint.Zero || handle == new nint(-1))
                return;
            if (GetConsoleMode(handle, out var mode) && (mode & enableVirtualTerminalProcessing) == 0)
                SetConsoleMode(handle, mode | enableVirtualTerminalProcessing);
        } catch {
            // Best-effort only; redirected streams or non-console hosts simply ignore this.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleMode(nint hConsoleHandle, uint dwMode);
}
