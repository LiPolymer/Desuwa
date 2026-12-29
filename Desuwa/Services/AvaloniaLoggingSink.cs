using System;
using System.Text;
using Avalonia;
using Avalonia.Logging;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

/// <summary>
/// Bridges Avalonia's internal <see cref="Avalonia.Logging.Logger.Sink"/> (binding errors, layout/render warnings)
/// into Desuwa's <see cref="ILoggerFactory"/>.
/// </summary>
internal sealed class AvaloniaLoggingSink(LogEventLevel minimumLevel = LogEventLevel.Warning) : ILogSink {
    sealed record CachedLogger(ILoggerFactory Factory, ILogger Logger);
    volatile CachedLogger? _cache;

    public bool IsEnabled(LogEventLevel level, string area) => level >= minimumLevel;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
        Emit(level, Format(area, messageTemplate, source, null));

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) =>
        Emit(level, Format(area, messageTemplate, source, propertyValues));

    ILogger GetLogger() {
        var factory = AppLogging.Factory;
        var cache = _cache;
        if (cache != null && ReferenceEquals(cache.Factory, factory))
            return cache.Logger;
        var logger = factory.CreateLogger("Avalonia");
        _cache = new CachedLogger(factory, logger);
        return logger;
    }

    void Emit(LogEventLevel level, string message) {
        var logger = GetLogger();
        var mapped = level switch {
            LogEventLevel.Verbose => LogLevel.Trace,
            LogEventLevel.Debug => LogLevel.Debug,
            LogEventLevel.Information => LogLevel.Information,
            LogEventLevel.Warning => LogLevel.Warning,
            LogEventLevel.Error => LogLevel.Error,
            LogEventLevel.Fatal => LogLevel.Critical,
            _ => LogLevel.Information
        };
        if (logger.IsEnabled(mapped))
            logger.Log(mapped, "{AvaloniaMessage}", message);
    }

    static string Format(string area, string template, object? source, object?[]? values) {
        var sb = new StringBuilder(template.Length + 32);
        sb.Append('[').Append(area).Append("] ");

        int valueIndex = 0;
        int pos = 0;
        while (pos < template.Length) {
            var c = template[pos++];
            if (c != '{') {
                sb.Append(c);
                continue;
            }
            if (pos < template.Length && template[pos] == '{') {
                sb.Append('{');
                pos++;
                continue;
            }
            sb.Append('\'');
            if (values != null && valueIndex < values.Length)
                sb.Append(values[valueIndex]);
            valueIndex++;
            sb.Append('\'');
            while (pos < template.Length && template[pos] != '}')
                pos++;
            if (pos < template.Length)
                pos++;
        }

        if (source != null) {
            sb.Append(" (").Append(source.GetType().Name).Append(" #");
            if (source is StyledElement se && !string.IsNullOrEmpty(se.Name))
                sb.Append(se.Name);
            else
                sb.Append(source.GetHashCode());
            sb.Append(')');
        }
        return sb.ToString();
    }
}
