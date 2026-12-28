using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Desuwa.Services;

internal readonly record struct LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Category,
    string Message,
    Exception? Exception = null);

/// <summary>
/// Builds and exposes the host <see cref="ILoggerFactory"/> backed by <see cref="RollingFileLoggerProvider"/>,
/// plus fancy ANSI Console + Debug providers in DEBUG builds.
/// </summary>
internal static class AppLogging {
    static volatile ILoggerFactory _factory = NullLoggerFactory.Instance;

    internal static ILoggerFactory Factory => _factory;

    internal static void SetGlobalFactory(ILoggerFactory factory) =>
        _factory = factory ?? NullLoggerFactory.Instance;

    internal static void ResetGlobalFactory() =>
        _factory = NullLoggerFactory.Instance;

    internal static ILogger CreateLogger(string category) => _factory.CreateLogger(category);
    internal static ILogger CreateLogger<T>() => _factory.CreateLogger(typeof(T).FullName ?? typeof(T).Name);

    internal static ILoggerFactory CreateFactory(
        string logDirectory,
        LogLevel minimumLevel,
        out RollingFileLoggerProvider fileProvider,
        bool? includeConsole = null,
        bool includeDebugSink = true,
        int retainedFiles = 14,
        int ringCapacity = 256,
        Func<DateTimeOffset>? clock = null) {
        var provider = new RollingFileLoggerProvider(logDirectory, minimumLevel, retainedFiles, ringCapacity, clock);
        fileProvider = provider;
        bool enableConsole = includeConsole ?? ConsoleHost.HasConsole;
        return LoggerFactory.Create(builder => {
            builder.SetMinimumLevel(minimumLevel);
            // Register via factory delegate so LoggerFactory owns and disposes the provider on shutdown.
            builder.Services.AddSingleton<ILoggerProvider>(_ => provider);
            if (enableConsole) {
                builder.AddConsoleFormatter<DesuwaConsoleFormatter, ConsoleFormatterOptions>();
                builder.AddConsole(options => options.FormatterName = DesuwaConsoleFormatter.FormatterName);
            }
#if DEBUG
            if (includeDebugSink)
                builder.AddDebug();
#endif
        });
    }
}

/// <summary>
/// Thread-safe daily rolling UTF-8 file <see cref="ILoggerProvider"/> with an in-memory ring buffer.
/// Never throws on storage/IO failures so logging cannot destabilize the host.
/// </summary>
internal sealed class RollingFileLoggerProvider : ILoggerProvider {
    readonly Lock _gate = new();
    readonly string _logDirectory;
    readonly LogLevel _minimumLevel;
    readonly int _retainedFiles;
    readonly int _ringCapacity;
    readonly Func<DateTimeOffset> _clock;
    readonly Queue<LogEntry> _ring;

    StreamWriter? _writer;
    DateOnly _currentDate;
    bool _disposed;

    public RollingFileLoggerProvider(
        string logDirectory,
        LogLevel minimumLevel = LogLevel.Information,
        int retainedFiles = 14,
        int ringCapacity = 256,
        Func<DateTimeOffset>? clock = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        _logDirectory = Path.GetFullPath(logDirectory);
        _minimumLevel = minimumLevel;
        _retainedFiles = Math.Max(1, retainedFiles);
        _ringCapacity = Math.Max(16, ringCapacity);
        _clock = clock ?? (() => DateTimeOffset.Now);
        _ring = new Queue<LogEntry>(_ringCapacity);
    }

    public string LogDirectory => _logDirectory;
    public event Action<LogEntry>? EntryWritten;

    public ILogger CreateLogger(string categoryName) {
        var name = string.IsNullOrWhiteSpace(categoryName) ? "Desuwa" : categoryName.Trim();
        return new CategoryLogger(this, name);
    }

    public IReadOnlyList<LogEntry> GetRecentEntries() {
        lock (_gate)
            return [.. _ring];
    }

    public void Flush() {
        lock (_gate) {
            try { _writer?.Flush(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }

    public void Dispose() {
        lock (_gate) {
            if (_disposed) return;
            _disposed = true;
            try { _writer?.Flush(); } catch { }
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }

    bool IsEnabled(LogLevel level) => !_disposed && level != LogLevel.None && level >= _minimumLevel;

    void Write(LogLevel level, string category, string message, Exception? exception) {
        if (!IsEnabled(level))
            return;

        var now = _clock();
        var entry = new LogEntry(now, level, category, message ?? string.Empty, exception);
        var formatted = FormatLine(entry);

        lock (_gate) {
            if (_disposed) return;
            if (_ring.Count >= _ringCapacity)
                _ring.Dequeue();
            _ring.Enqueue(entry);

            try {
                EnsureWriter(DateOnly.FromDateTime(now.LocalDateTime));
                _writer?.WriteLine(formatted);
                if (level >= LogLevel.Warning)
                    _writer?.Flush();
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
        }

        try { EntryWritten?.Invoke(entry); }
        catch { /* Listeners must not break logging. */ }
    }

    void EnsureWriter(DateOnly date) {
        if (_writer != null && _currentDate == date)
            return;

        try { _writer?.Flush(); } catch { }
        try { _writer?.Dispose(); } catch { }
        _writer = null;

        Directory.CreateDirectory(_logDirectory);
        var path = Path.Combine(_logDirectory, $"desuwa-{date:yyyyMMdd}.log");
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) {
            AutoFlush = false
        };
        _currentDate = date;
        PruneOldLogs();
    }

    void PruneOldLogs() {
        try {
            var files = Directory.GetFiles(_logDirectory, "desuwa-*.log");
            if (files.Length <= _retainedFiles)
                return;
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            int toDelete = files.Length - _retainedFiles;
            for (int i = 0; i < toDelete; i++) {
                try { File.Delete(files[i]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string FormatLine(in LogEntry entry) {
        var tag = entry.Level switch {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "INF"
        };
        var ts = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
        if (entry.Exception == null)
            return $"{ts} [{tag}] [{entry.Category}] {entry.Message}";
        return $"{ts} [{tag}] [{entry.Category}] {entry.Message}{Environment.NewLine}{entry.Exception}";
    }

    sealed class CategoryLogger(RollingFileLoggerProvider owner, string category) : ILogger {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => owner.IsEnabled(level);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
            if (!owner.IsEnabled(logLevel))
                return;
            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception == null)
                return;
            owner.Write(logLevel, category, message, exception);
        }
    }
}
