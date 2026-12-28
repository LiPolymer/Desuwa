using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Desuwa.Framework.Logging;

namespace Desuwa.Services;

/// <summary>
/// Thread-safe daily rolling file logger with an in-memory ring buffer and DEBUG output sink.
/// Never throws on storage/IO failures so logging cannot destabilize the host.
/// </summary>
internal sealed class AppLoggerFactory : IDesuwaLoggerFactory, IDisposable {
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

    public AppLoggerFactory(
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

    public IDesuwaLogger CreateLogger(string category) {
        var name = string.IsNullOrWhiteSpace(category) ? "Desuwa" : category.Trim();
        return new ScopedLogger(this, name);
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

    bool IsEnabled(LogLevel level) => !_disposed && level >= _minimumLevel;

    void Write(LogLevel level, string category, string message, Exception? exception) {
        if (!IsEnabled(level))
            return;

        var now = _clock();
        var entry = new LogEntry(now, level, category, message ?? string.Empty, exception);
        var formatted = FormatLine(entry);

#if DEBUG
        Debug.WriteLine(formatted);
#endif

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

    sealed class ScopedLogger(AppLoggerFactory owner, string category) : IDesuwaLogger {
        public string Category => category;
        public bool IsEnabled(LogLevel level) => owner.IsEnabled(level);
        public void Log(LogLevel level, string message, Exception? exception = null) =>
            owner.Write(level, category, message, exception);
    }
}
