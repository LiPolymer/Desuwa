namespace Desuwa.Framework.Logging;

public enum LogLevel {
    Trace = 0,
    Debug = 1,
    Information = 2,
    Warning = 3,
    Error = 4,
    Critical = 5
}

public readonly record struct LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Category,
    string Message,
    Exception? Exception = null);

/// <summary>Lightweight structured logger exposed to the host and plugins.</summary>
public interface IDesuwaLogger {
    string Category { get; }
    bool IsEnabled(LogLevel level);
    void Log(LogLevel level, string message, Exception? exception = null);
}

/// <summary>Creates category-scoped <see cref="IDesuwaLogger"/> instances.</summary>
public interface IDesuwaLoggerFactory {
    IDesuwaLogger CreateLogger(string category);
}

public sealed class NullDesuwaLogger : IDesuwaLogger {
    public static NullDesuwaLogger Instance { get; } = new("none");

    public NullDesuwaLogger(string category) => Category = category;

    public string Category { get; }
    public bool IsEnabled(LogLevel level) => false;
    public void Log(LogLevel level, string message, Exception? exception = null) { }
}

public sealed class NullDesuwaLoggerFactory : IDesuwaLoggerFactory {
    public static NullDesuwaLoggerFactory Instance { get; } = new();

    NullDesuwaLoggerFactory() { }

    public IDesuwaLogger CreateLogger(string category) =>
        string.IsNullOrWhiteSpace(category) ? NullDesuwaLogger.Instance : new NullDesuwaLogger(category);
}

public static class DesuwaLoggerExtensions {
    public static IDesuwaLogger CreateLogger<T>(this IDesuwaLoggerFactory factory) {
        ArgumentNullException.ThrowIfNull(factory);
        return factory.CreateLogger(typeof(T).Name);
    }

    public static void Trace(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Trace, message, exception);

    public static void Debug(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Debug, message, exception);

    public static void Info(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Information, message, exception);

    public static void Warn(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Warning, message, exception);

    public static void Error(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Error, message, exception);

    public static void Critical(this IDesuwaLogger logger, string message, Exception? exception = null) =>
        logger.Log(LogLevel.Critical, message, exception);
}
