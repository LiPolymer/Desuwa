using Desuwa.Framework.Plugins;
using Microsoft.Extensions.Logging;

namespace DesuwaPlugin.Services;

public sealed class SampleHostedService : IPluginHostedService {
    ILogger? _logger;

    public void Start(IServiceProvider services, CancellationToken lifetime) {
        var factory = services.GetService(typeof(ILoggerFactory)) as ILoggerFactory;
        _logger = factory?.CreateLogger<SampleHostedService>();
        _logger?.LogInformation("Desuwa Plugin Template hosted service started.");
        lifetime.Register(() => _logger?.LogInformation("Desuwa Plugin Template hosted service stopping."));
    }

    public void Dispose() {
        _logger?.LogInformation("Desuwa Plugin Template hosted service disposed.");
    }
}
